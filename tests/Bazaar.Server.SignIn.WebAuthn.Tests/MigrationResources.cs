using System.Text;
using Bazaar.Server.SignIn.WebAuthn.Credentials;

namespace Bazaar.Server.SignIn.WebAuthn.Tests;

/// <summary>The embedded <c>sign_in_webauthn</c> migrations, read from the Postgres provider's assembly.</summary>
internal static class WebAuthnMigrations
{
    /// <summary>The migration files of the namespace, by file name, in ascending order (the order the runner applies them).</summary>
    public static IReadOnlyList<(string Name, string Sql)> Ordered()
    {
        var assembly = typeof(PostgresPasskeyCredentialStore).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".sign_in_webauthn.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n => (Name: n[(n.IndexOf(".sign_in_webauthn.", StringComparison.Ordinal) + 1)..], Resource: n))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => (x.Name, Read(assembly, x.Resource)))
            .ToList();
    }

    /// <summary>The SQL of one migration, by its file name (for example <c>0002_migrate_passkey_credential.sql</c>).</summary>
    public static string Sql(string fileName)
    {
        var (_, sql) = Ordered().Single(m => m.Name.EndsWith(fileName, StringComparison.Ordinal));
        return sql;
    }

    private static string Read(System.Reflection.Assembly assembly, string resource)
    {
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
