using System.Reflection;

namespace Bazaar.Testing.ModuleContracts;

/// <summary>
/// Reads the public surface of a compiled assembly into an <see cref="ApiSnapshot"/>. One line per public type, nested
/// type, constructor, method, property, field and event, using a stable id form (<c>T:</c>, <c>M:</c>, <c>P:</c>,
/// <c>F:</c>, <c>E:</c>). Compiler-generated and accessor members are skipped, because their properties and events carry them.
/// </summary>
public static class ApiSurfaceReader
{
    private const BindingFlags _members = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    public static ApiSnapshot Read(Assembly assembly, ModuleApiVersion version)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var members = new List<ApiMember>();
        foreach (var type in assembly.GetExportedTypes().Where(IsStable))
        {
            members.Add(new ApiMember(TypeId(type), IsObsolete(type)));
            AddMembers(type, members);
        }

        return new ApiSnapshot(version, members);
    }

    /// <summary>Reads an assembly from disk. The caller owns the path, which must be a built module dll.</summary>
    public static ApiSnapshot ReadFile(string assemblyPath, ModuleApiVersion version) =>
        Read(Assembly.LoadFrom(Path.GetFullPath(assemblyPath)), version);

    private static void AddMembers(Type type, List<ApiMember> members)
    {
        foreach (var ctor in type.GetConstructors(_members))
        {
            if (!IsStable(ctor))
            {
                continue;
            }

            members.Add(new ApiMember($"M:{type.FullName}.#ctor({Parameters(ctor)})", IsObsolete(ctor)));
        }

        foreach (var method in type.GetMethods(_members).Where(m => !m.IsSpecialName && IsStable(m)))
        {
            members.Add(new ApiMember($"M:{type.FullName}.{method.Name}{GenericArity(method)}({Parameters(method)})", IsObsolete(method)));
        }

        foreach (var property in type.GetProperties(_members).Where(IsStable))
        {
            members.Add(new ApiMember($"P:{type.FullName}.{property.Name}", IsObsolete(property)));
        }

        foreach (var field in type.GetFields(_members).Where(IsStable))
        {
            members.Add(new ApiMember($"F:{type.FullName}.{field.Name}", IsObsolete(field)));
        }

        foreach (var evt in type.GetEvents(_members).Where(IsStable))
        {
            members.Add(new ApiMember($"E:{type.FullName}.{evt.Name}", IsObsolete(evt)));
        }
    }

    private static bool IsStable(Type type) => !type.Name.StartsWith('<') && !type.Name.Contains('<', StringComparison.Ordinal);

    private static bool IsStable(MemberInfo member) => !member.Name.StartsWith('<') && !member.Name.Contains('<', StringComparison.Ordinal) && member.Name != "value__";

    private static string TypeId(Type type) => $"T:{type.FullName}";

    private static string GenericArity(MethodInfo method) =>
        method.IsGenericMethodDefinition ? $"`{method.GetGenericArguments().Length}" : string.Empty;

    private static string Parameters(MethodBase method) =>
        string.Join(",", method.GetParameters().Select(p => p.ParameterType.ToString()));

    private static bool IsObsolete(MemberInfo member) => member.GetCustomAttribute<ObsoleteAttribute>() is not null;
}
