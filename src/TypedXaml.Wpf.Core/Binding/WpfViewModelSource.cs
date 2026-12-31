using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Framework;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>The model contract proposed by migration or requested by an explicit Auto scope.</summary>
internal sealed record WpfViewModelSource(INamedTypeSymbol Type, string Evidence)
{
    private static readonly SymbolDisplayFormat MetadataName = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

    // The parser and compiler worker can reuse the same XAML after the C# changes.
    // Resolve Auto against the current compilation, after XAML base types have been added.
    internal static INamedTypeSymbol? ResolveDeclaredType(XamlObjectNode node, BindingContext context,
        CancellationToken token = default)
    {
        var declared = TypeResolver.ResolveTypeToken(node.DataType!, context) as INamedTypeSymbol;
        if (declared is not null || node.DataType != "Auto" || context.NativePathQuery?.SupportsEditor311 == false ||
            !ReferenceEquals(node, context.Document.RootObject) || context.Document.ClassFullName is not { Length: > 0 } viewName ||
            node.PropertyAssignments.Any(a => OverridesContext(a.PropertyName, a.XmlNamespace)) ||
            node.PropertyElements.Any(p => OverridesContext(p.PropertyName, p.XmlNamespace)))
            return declared;

        return FromConstructor(context.Compilation, viewName, token, out _)?.Type;

        static bool OverridesContext(string name, string ns) =>
            ns != WpfXmlNamespaces.BlendDesign && (name == "DataContext" || name.EndsWith(".DataContext", StringComparison.Ordinal));
    }

    // Unlike read-only binding analysis, a cast or a DataContextChanged handler
    // cannot establish the contract we are about to write to the document.
    internal static WpfViewModelSource? FromConstructor(Compilation compilation, string viewName,
        CancellationToken token, out bool uncertain)
    {
        uncertain = false;
        if (compilation.GetTypeByMetadataName(viewName) is not { } view ||
            compilation.GetTypeByMetadataName("System.Windows.FrameworkElement") is not { } framework ||
            framework.GetMembers("DataContext").OfType<IPropertySymbol>().FirstOrDefault() is not { } property)
            return null;
        var constructors = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        WpfViewModelSource? result = null;
        foreach (var reference in view.DeclaringSyntaxReferences)
        {
            token.ThrowIfCancellationRequested();
            var declaration = reference.GetSyntax(token);
            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            foreach (var node in declaration.DescendantNodes(n => n == declaration || n is not BaseTypeDeclarationSyntax))
            {
                token.ThrowIfCancellationRequested();
                // A dependency property reference can be passed to SetValue, ClearValue,
                // SetBinding, or another helper without writing the CLR property.
                if (node is IdentifierNameSyntax { Identifier.ValueText: "DataContextProperty" } identifier &&
                    model.GetSymbolInfo(identifier, token).Symbol is IFieldSymbol field &&
                    SymbolEqualityComparer.Default.Equals(field.ContainingType, framework))
                {
                    if (identifier.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } call &&
                        model.GetOperation(call, token) is IInvocationOperation operation &&
                        UnrelatedReceiver(operation.Instance) &&
                        (SymbolEqualityComparer.Default.Equals(operation.TargetMethod.ContainingType, framework) ||
                         SymbolEqualityComparer.Default.Equals(operation.TargetMethod.ContainingType,
                             compilation.GetTypeByMetadataName("System.Windows.DependencyObject"))))
                        continue;
                    uncertain = true;
                    return null;
                }
                if (node is not AssignmentExpressionSyntax assignment ||
                    !assignment.Left.DescendantNodesAndSelf().Any(n => n is IdentifierNameSyntax { Identifier.ValueText: "DataContext" }))
                    continue;
                var target = (model.GetOperation(assignment, token) as IAssignmentOperation)?.Target;
                if (target is IPropertyReferenceOperation other)
                {
                    if (!SymbolEqualityComparer.Default.Equals(other.Property, property) || UnrelatedReceiver(other.Instance))
                        continue;
                    if (other.Instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } &&
                        assignment.Parent is InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax })
                        continue;
                }

                uncertain = true;
                if (target is not IPropertyReferenceOperation
                    { Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } } ||
                    assignment.Left is not (IdentifierNameSyntax or
                        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax })) return null;
                var constructor = assignment.Parent switch
                {
                    ExpressionStatementSyntax { Parent: BlockSyntax { Parent: ConstructorDeclarationSyntax c } } => c,
                    ArrowExpressionClauseSyntax { Parent: ConstructorDeclarationSyntax c } => c,
                    _ => null
                };
                if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || constructor is null ||
                    constructor.DescendantNodes(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                        .Any(node => node is GotoStatementSyntax || node is ReturnStatementSyntax && node.SpanStart < assignment.SpanStart) ||
                    model.GetDeclaredSymbol(constructor, token) is not { } symbol || !constructors.Add(symbol)) return null;

                ExpressionSyntax value = assignment.Right;
                if (value is BinaryExpressionSyntax { Right: ThrowExpressionSyntax } guard &&
                    guard.IsKind(SyntaxKind.CoalesceExpression)) value = guard.Left;
                if (value is not ObjectCreationExpressionSyntax &&
                    (value is not IdentifierNameSyntax || model.GetSymbolInfo(value, token).Symbol is not IParameterSymbol parameter ||
                     !SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, symbol))) return null;
                if (model.GetTypeInfo(value, token).Type is not INamedTypeSymbol type || !CanUse(type, compilation, token) ||
                    result is not null && !SymbolEqualityComparer.Default.Equals(result.Type, type)) return null;

                var line = assignment.GetLocation().GetLineSpan();
                var file = string.IsNullOrEmpty(line.Path) ? "Code-behind" : Path.GetFileName(line.Path);
                var source = value is IdentifierNameSyntax parameterName ? parameterName.Identifier.Text : "new " + type.Name + "(…)";
                if (value != assignment.Right) source += " ?? throw …";
                result ??= new WpfViewModelSource(type, $"{file}:{line.StartLinePosition.Line + 1}  ·  DataContext = {source}");
            }
        }
        if (result is null || view.InstanceConstructors.Any(ctor => !constructors.Contains(ctor))) return null;
        uncertain = false;
        return result;

        // A sibling control cannot be this view. Keep possible aliases (such as
        // FrameworkElement, this view or a derived view) in the competing-write check.
        bool UnrelatedReceiver(IOperation? operation) =>
            operation?.Type is INamedTypeSymbol { TypeKind: TypeKind.Class } receiver &&
            !TypeMemberFinder.IsSameOrDerivedFrom(view, receiver) &&
            !TypeMemberFinder.IsSameOrDerivedFrom(receiver, view);
    }

    internal static WpfViewModelSource? Selected(Compilation compilation, string metadataName, CancellationToken token) =>
        compilation.GetTypeByMetadataName(metadataName) is { } type && CanUse(type, compilation, token)
            ? new WpfViewModelSource(type, "Selected explicitly for this view.") : null;

    private static bool CanUse(INamedTypeSymbol type, Compilation compilation, CancellationToken token) =>
        type is { TypeKind: TypeKind.Class, Arity: 0, ContainingType: null, IsAbstract: false, IsFileLocal: false } &&
        type.CanBeReferencedByName && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) &&
        WpfCompiledBinding.IsReadSource(type, requiresNotifications: true, explicitSource: false) &&
        (type.IsSealed || WpfBindingPathValidator.HasClosedModelType(type, compilation, token));

    // Enumerating projects is reserved for an explicit invocation, never a caret move.
    // The editable picker can also resolve a fully qualified type from a referenced DLL.
    internal static string[] Choices(IReadOnlyList<Compilation> owners, CancellationToken token)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var first = owners[0];
        foreach (var project in new[] { first }.Concat(first.References.OfType<CompilationReference>().Select(r => r.Compilation)))
        {
            foreach (var type in project.GetSymbolsWithName(static _ => true, SymbolFilter.Type, token).OfType<INamedTypeSymbol>())
            {
                token.ThrowIfCancellationRequested();
                if (!CanUse(type, project, token)) continue;
                var name = type.ToDisplayString(MetadataName);
                if (owners.All(owner => Selected(owner, name, token) is { } selected &&
                    selected.Type.ContainingAssembly.Identity.Name == type.ContainingAssembly.Identity.Name))
                    names.Add(name);
            }
        }
        return names.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    internal bool AddScope(Compilation compilation, string text, ref XamlDocumentModel document,
        WpfBindingMigrationEdits xml, ImmutableArray<WpfBindingMigrationEdit>.Builder edits)
    {
        var anchor = xml.Root.Attribute(XName.Get("Class", WpfXmlNamespaces.Xaml));
        if (anchor is null) return false;
        var ns = Type.ContainingNamespace.IsGlobalNamespace ? "" : Type.ContainingNamespace.ToDisplayString(MetadataName);
        var uri = "clr-namespace:" + ns;
        if (!SymbolEqualityComparer.Default.Equals(Type.ContainingAssembly, compilation.Assembly))
            uri += ";assembly=" + Type.ContainingAssembly.Identity.Name;
        var prefix = xml.Root.Attributes().FirstOrDefault(a => a.Name.Namespace == XNamespace.Xmlns &&
            a.Value == uri)?.Name.LocalName;
        if (prefix is null)
        {
            var used = xml.Root.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration)
                .Select(a => a.Name.LocalName).Concat(document.XmlNamespaces.Keys).ToImmutableHashSet(StringComparer.Ordinal);
            prefix = "vm";
            for (var index = 1; used.Contains(prefix); index++)
                prefix = "vm" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var (line, column) = WpfBindingMigrationEdits.Position(anchor);
            if (line <= 0 || column <= 0) return false;
            var insertion = SourceText.From(text).Lines[line - 1].Start + column - 1;
            var mapping = new XAttribute(XNamespace.Xmlns + prefix, uri);
            edits.Add(new WpfBindingMigrationEdit(insertion, "", mapping + " "));
            // Keep authored UTF-16 coordinates for the rest of the edits.
            xml.Root.Add(mapping);
            document = document with
            {
                XmlNamespaces = document.XmlNamespaces.SetItem(prefix, uri),
                RootObject = document.RootObject with
                {
                    XmlNamespaces = (document.RootObject.XmlNamespaces ?? document.XmlNamespaces).SetItem(prefix, uri)
                }
            };
        }

        var proposed = prefix + ":" + Type.Name;
        if (!xml.AddRootScope(edits, anchor, proposed)) return false;
        document = document with { RootObject = document.RootObject with { DataType = proposed } };
        return true;
    }
}
