using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bazaar.Server.CodeGraph;

/// <summary>What the syntax tree of one C# file says: the namespaces it sits in, its usings, the types it declares, and every simple name it uses.</summary>
internal sealed record CSharpFileFacts(
    IReadOnlyList<string> Namespaces,
    IReadOnlyList<string> Usings,
    IReadOnlyList<DeclaredType> Declared,
    IReadOnlySet<string> UsedNames);

/// <summary>A type a file declares, with the namespace it is declared in (empty for the global namespace).</summary>
internal readonly record struct DeclaredType(string Name, string Namespace);

/// <summary>Syntax-only extraction (docs/design/code-project-graph.md, Extraction): no Compilation, no references, no build.</summary>
internal static class CSharpExtractor
{
    public static CSharpFileFacts Extract(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var namespaces = new SortedSet<string>(StringComparer.Ordinal);
        var usings = new SortedSet<string>(StringComparer.Ordinal);
        var declared = new List<DeclaredType>();
        var used = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case BaseNamespaceDeclarationSyntax ns:
                    namespaces.Add(ns.Name.ToString());
                    break;
                case UsingDirectiveSyntax { StaticKeyword.RawKind: 0, Alias: null, Name: { } name }:
                    usings.Add(name.ToString());
                    break;
                case BaseTypeDeclarationSyntax type:
                    declared.Add(new DeclaredType(type.Identifier.ValueText, NamespaceOf(type)));
                    break;
                case DelegateDeclarationSyntax del:
                    declared.Add(new DeclaredType(del.Identifier.ValueText, NamespaceOf(del)));
                    break;
                case IdentifierNameSyntax id:
                    AddUsed(used, id.Identifier.ValueText, id);
                    break;
                case GenericNameSyntax generic:
                    AddUsed(used, generic.Identifier.ValueText, generic);
                    break;
            }
        }

        return new CSharpFileFacts([.. namespaces], [.. usings], declared, used);
    }

    private static void AddUsed(HashSet<string> used, string name, SyntaxNode node)
    {
        used.Add(name);
        // [Foo] means FooAttribute.
        if (node.Parent is AttributeSyntax or QualifiedNameSyntax { Parent: AttributeSyntax })
        {
            used.Add(name + "Attribute");
        }
    }

    private static string NamespaceOf(SyntaxNode node)
    {
        var parts = new List<string>();
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is BaseNamespaceDeclarationSyntax ns)
            {
                parts.Add(ns.Name.ToString());
            }
        }

        parts.Reverse();
        return string.Join('.', parts);
    }
}
