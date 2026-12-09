using System.Collections;
using System.Reflection;

namespace Bazaar.Distribution;

/// <summary>An entry that was loaded: the instance, the entry that named it and whether it applies on this operating system.</summary>
/// <typeparam name="T">The module interface the program composes.</typeparam>
/// <param name="Instance">The loaded module.</param>
/// <param name="Entry">The entry that produced it.</param>
public sealed record LoadedModule<T>(T Instance, DistributionEntry Entry)
    where T : class
{
    /// <summary>True when the entry is registered on the running operating system.</summary>
    public bool Applies => Entry.AppliesHere();
}

/// <summary>Turns a <see cref="DistributionManifest"/> into module instances by loading each named assembly and type.</summary>
public static class DistributionLoader
{
    private const BindingFlags _staticMember = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;

    /// <summary>
    /// Loads every entry, in manifest order. An entry with a <see cref="DistributionEntry.Member"/> may yield several instances. A caller
    /// may hand in instances it already holds (<paramref name="supplied"/>): an entry whose type is exactly the instance's type uses that
    /// instance instead of constructing one, so a head can keep a reference to a module it composes.
    /// </summary>
    /// <typeparam name="T">The interface every module implements.</typeparam>
    /// <exception cref="DistributionException">An assembly, type or member cannot be found, or the result is not a <typeparamref name="T"/>.</exception>
    public static IReadOnlyList<LoadedModule<T>> Load<T>(DistributionManifest manifest, IEnumerable<T>? supplied = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(manifest);

        return LoadEntries(manifest, manifest.Entries.Where(static e => e.Role is null), supplied);
    }

    /// <summary>Loads the entries that carry <paramref name="role"/> (for example <c>service</c>), in manifest order.</summary>
    /// <typeparam name="T">The interface every module of that role implements.</typeparam>
    /// <param name="manifest">The manifest.</param>
    /// <param name="role">The role name, compared ignoring case.</param>
    /// <exception cref="DistributionException">An assembly, type or member cannot be found, or the result is not a <typeparamref name="T"/>.</exception>
    public static IReadOnlyList<LoadedModule<T>> LoadRole<T>(DistributionManifest manifest, string role)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrEmpty(role);
        return LoadEntries<T>(manifest, manifest.Entries.Where(e => string.Equals(e.Role, role, StringComparison.OrdinalIgnoreCase)), null);
    }

    private static List<LoadedModule<T>> LoadEntries<T>(DistributionManifest manifest, IEnumerable<DistributionEntry> entries, IEnumerable<T>? supplied)
        where T : class
    {
        var byType = (supplied ?? []).ToDictionary(s => s.GetType());
        var result = new List<LoadedModule<T>>();
        foreach (var entry in entries)
        {
            var type = Resolve(manifest, entry);
            if (entry.Member is null && byType.TryGetValue(type, out var given))
            {
                result.Add(new LoadedModule<T>(given, entry));
                continue;
            }

            foreach (var instance in Create<T>(manifest, entry, type))
            {
                result.Add(new LoadedModule<T>(instance, entry));
            }
        }

        return result;
    }

    private static Type Resolve(DistributionManifest manifest, DistributionEntry entry)
    {
        Assembly assembly;
        try
        {
            assembly = Assembly.Load(new AssemblyName(entry.Assembly));
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            throw new DistributionException(
                $"'{manifest.Program}' lists assembly '{entry.Assembly}' for {entry.Type}, but it cannot be loaded. Reference its project from the program or drop the entry: {ex.Message}",
                ex);
        }

        return assembly.GetType(entry.Type, throwOnError: false)
            ?? throw new DistributionException($"'{manifest.Program}' lists {entry.Type}, but assembly '{entry.Assembly}' has no such type.");
    }

    private static IEnumerable<T> Create<T>(DistributionManifest manifest, DistributionEntry entry, Type type)
        where T : class
    {
        object? value;
        if (entry.Member is null)
        {
            // A parameterless constructor, or one whose every parameter has a default value (a component that takes optional test seams).
            var constructor = type.GetConstructor(Type.EmptyTypes)
                ?? type.GetConstructors().FirstOrDefault(c => c.GetParameters().All(p => p.HasDefaultValue));
            if (constructor is null)
            {
                throw new DistributionException($"'{manifest.Program}' lists {entry.Type}, which has no public constructor that needs no arguments. Name a static 'member' that supplies it.");
            }

            value = constructor.Invoke(constructor.GetParameters().Select(p => p.DefaultValue).ToArray());
        }
        else if (type.GetProperty(entry.Member, _staticMember) is { } property)
        {
            value = property.GetValue(null);
        }
        else if (type.GetField(entry.Member, _staticMember) is { } field)
        {
            value = field.GetValue(null);
        }
        else if (type.GetMethod(entry.Member, _staticMember, Type.EmptyTypes) is { } method)
        {
            value = method.Invoke(null, null);
        }
        else
        {
            throw new DistributionException($"'{manifest.Program}' lists {entry.Type}.{entry.Member}, but the type has no public static property, field or parameterless method of that name.");
        }

        if (value is T single)
        {
            yield return single;
            yield break;
        }

        if (value is IEnumerable many and not string)
        {
            foreach (var item in many)
            {
                yield return item as T
                    ?? throw new DistributionException($"'{manifest.Program}' lists {entry.Type}.{entry.Member}, which yielded {item?.GetType().FullName ?? "null"}, not a {typeof(T).Name}.");
            }

            yield break;
        }

        throw new DistributionException($"'{manifest.Program}' lists {entry.Type}{(entry.Member is null ? "" : "." + entry.Member)}, which is not a {typeof(T).Name}.");
    }
}
