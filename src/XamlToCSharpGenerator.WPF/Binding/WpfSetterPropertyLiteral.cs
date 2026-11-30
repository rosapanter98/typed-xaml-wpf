using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

// Resolve literal Setter.Property owners while their lexical namespaces and
// source/reference identity are available, before emission loses that context.
internal static class WpfSetterPropertyLiteral
{
    internal static bool TryConvert(string text, IPropertySymbol property, BindingContext context,
        int line, int column, out string expression)
    {
        expression = string.Empty;
        if (!WpfBindingOptions.IsGeneratedCSharp(context) || property.Name != "Property" ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "Setter", context.Compilation, out var setter) || setter is null ||
            TypeMemberFinder.FindProperty(setter, "Property") is not { } canonical ||
            !SymbolEqualityComparer.Default.Equals(property.OriginalDefinition, canonical.OriginalDefinition)) return false;

        var token = text.Trim();
        // The shared splitter accepts binding-path parentheses and spaced dots.
        // Do not repair those forms or reinterpret escaped/dynamic values here.
        if (token.Length == 0 || token[0] == '{' || token.Any(char.IsWhiteSpace) ||
            !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(token, out var ownerToken, out var member) ||
            token != ownerToken + "." + member) return false;
        var prefix = string.Empty;
        var localName = ownerToken;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(ownerToken, ':', out var explicitPrefix, out var name))
        {
            if (ownerToken != explicitPrefix + ":" + name) return false;
            prefix = explicitPrefix;
            localName = name;
        }
        var owner = context.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace)
            ? TypeResolver.ResolveTypeSymbol(xmlNamespace, localName, ImmutableArray<string>.Empty, context) : null;
        if (owner is null) return TryReportUnresolvedOwner(ownerToken, member, context, line, column, out expression);
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyProperty", context.Compilation, out var dp) ||
            dp is null) return false;
        foreach (var current in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var members = current.GetMembers(member + "Property");
            if (members.IsEmpty) continue;
            // A hiding declaration must not silently select a base field.
            var field = members.OfType<IFieldSymbol>().FirstOrDefault(candidate => candidate.IsStatic &&
                candidate.DeclaredAccessibility == Accessibility.Public && SymbolEqualityComparer.Default.Equals(candidate.Type, dp));
            if (field is null) return false;
            var caller = (ISymbol?)context.Compilation.GetTypeByMetadataName(context.Document.ClassFullName ?? string.Empty)
                ?? context.Compilation.Assembly;
            if (!context.Compilation.IsSymbolAccessibleWithin(field, caller) || !CanEmitType(field.ContainingType, context.Compilation))
            {
                context.Diagnostics.Add(new DiagnosticInfo("WXSG0201",
                    "Cannot emit Setter.Property '" + token + "' without changing its selected dependency-property owner.",
                    context.Document.FilePath, line, column, true));
                expression = "default(global::System.Windows.DependencyProperty)";
                return true;
            }
            expression = field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." +
                CodeGenUtilities.EscapeIdentifier(field.Name);
            return true;
        }
        return false;
    }

    private static bool TryReportUnresolvedOwner(string ownerToken, string member, BindingContext context,
        int line, int column, out string expression)
    {
        expression = string.Empty;
        var colon = ownerToken.IndexOf(':');
        var localName = colon < 0 ? ownerToken : ownerToken.Substring(colon + 1);
        // Diagnose only simple lexical QNames. Keep malformed/legacy CLR type
        // strings on their prior path, and leave successful nested types alone.
        if (colon == 0 || localName.Length == 0 || localName.IndexOf('.') >= 0) return false;
        try
        {
            if (colon >= 0) XmlConvert.VerifyNCName(ownerToken.Substring(0, colon));
            XmlConvert.VerifyNCName(localName);
            XmlConvert.VerifyNCName(member);
        }
        catch (XmlException) { return false; }
        context.Diagnostics.Add(new DiagnosticInfo("WXSG0201",
            "Cannot resolve Setter.Property owner '" + ownerToken + "' in its XAML namespace.",
            context.Document.FilePath, line, column, true));
        expression = "default(global::System.Windows.DependencyProperty)";
        return true;
    }

    // A constructed declaring type can select a different static field even
    // when its generic definition matches. Check every emitted type argument.
    private static bool CanEmitTypeArgument(ITypeSymbol type, Compilation compilation) => type switch
    {
        INamedTypeSymbol named => CanEmitType(named, compilation),
        IArrayTypeSymbol array => (array.Rank != 1 || array.IsSZArray) && array.Sizes.IsDefaultOrEmpty &&
            array.LowerBounds.IsDefaultOrEmpty && array.CustomModifiers.IsDefaultOrEmpty &&
            CanEmitTypeArgument(array.ElementType, compilation),
        _ => false
    };

    private static bool CanEmitType(INamedTypeSymbol type, Compilation compilation)
    {
        var names = new Stack<string>();
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsUnboundGenericType || current.TypeArguments.Any(argument => !CanEmitTypeArgument(argument, compilation)))
                return false;
            names.Push(current.MetadataName);
        }
        var metadataName = string.Join("+", names);
        var namespaces = new Stack<string>();
        for (var current = type.ContainingNamespace; !current.IsGlobalNamespace; current = current.ContainingNamespace)
            namespaces.Push(current.Name);
        if (namespaces.Count != 0) metadataName = string.Join(".", namespaces) + "." + metadataName;
        if (!SymbolEqualityComparer.Default.Equals(compilation.GetTypeByMetadataName(metadataName), type.OriginalDefinition)) return false;
        if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)) return true;
        return compilation.References.Any(reference =>
            (reference.Properties.Aliases.IsDefaultOrEmpty || reference.Properties.Aliases.Contains("global")) &&
            SymbolEqualityComparer.Default.Equals(compilation.GetAssemblyOrModuleSymbol(reference), type.ContainingAssembly));
    }
}
