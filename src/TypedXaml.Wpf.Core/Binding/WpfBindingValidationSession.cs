using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TypedXaml.Wpf.Core.Binding;

// One Native page only. Original compilations and declaration trees remain intact;
// private validation snapshots are never used for XAML scope/type resolution.
internal sealed class WpfBindingValidationSession
{
    // The first read still goes through the generated C# probe. Share only the fact
    // that a public scalar getter resolved to this exact declaration, never the
    // temporary compilation, its diagnostics, or an entire page's binding decisions.
    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<IPropertySymbol, byte>> ProvenGetters = new();
    private ConcurrentDictionary<IPropertySymbol, byte>? getters;
    private bool? simpleOwner;
    private readonly Dictionary<Query, Request> requests = new();
    private Compilation? inputCompilation;
    private Compilation? baseCompilation;
    private int nextMethod;

    internal bool Unsupported { get; private set; }
    internal bool HasPending => requests.Values.Any(request => request.Snapshot is null);

    internal bool TryReuseGetter(BindingContext context, IPropertySymbol property, bool requiresNotifications,
        out IPropertySymbol? candidate)
    {
        candidate = null;
        var source = context.DataType!;
        if (context.NativeTemplateFactoryOwner is not null || !ReferenceEquals(context.Compilation, baseCompilation) ||
            source is not { TypeKind: TypeKind.Class, IsSealed: true, Arity: 0, ContainingType: null, IsFileLocal: false } ||
            property is not { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false,
                GetMethod.DeclaredAccessibility: Accessibility.Public } ||
            property.Type is not ({ SpecialType: SpecialType.System_String } or
                { TypeKind: TypeKind.Struct, SpecialType: not SpecialType.None }) ||
            !SymbolEqualityComparer.Default.Equals(property.ContainingType, source) ||
            !SymbolEqualityComparer.Default.Equals(source.ContainingAssembly, context.Compilation.Assembly) ||
            !source.GetAttributes().IsEmpty || !property.GetAttributes().IsEmpty || !property.GetMethod.GetAttributes().IsEmpty ||
            !WpfCompiledBinding.IsReadSource(source, requiresNotifications, explicitSource: false) ||
            !(simpleOwner ??= CanShareGetter(context))) return false;
        candidate = property;
        getters ??= ProvenGetters.GetValue(context.Compilation, static _ => new(SymbolEqualityComparer.Default));
        return getters.ContainsKey(property);
    }

    internal void RecordGetterProof(IPropertySymbol source, IPropertySymbol validated)
    {
        if (getters is null || source.DeclaringSyntaxReferences.Length != 1 ||
            validated.DeclaringSyntaxReferences.Length != 1) return;
        var original = source.DeclaringSyntaxReferences[0];
        var resolved = validated.DeclaringSyntaxReferences[0];
        if (original.SyntaxTree != resolved.SyntaxTree || original.Span != resolved.Span) return;
        getters.TryAdd(source, 0);
    }

    private static bool CanShareGetter(BindingContext context)
    {
        // Probes live in the page's partial class. Preserve diagnostics from malformed
        // declarations, reserved names and generated or generic template hosts.
        const string probe = "__WXSG_ValidateTypedPath";
        if (context.Document.ClassFullName is not { } name ||
            context.Compilation.GetTypeByMetadataName(name) is not
                { TypeKind: TypeKind.Class, Arity: 0, ContainingType: null, IsStatic: false, IsRecord: false, IsFileLocal: false } owner ||
            owner.Name.StartsWith(probe, StringComparison.Ordinal) ||
            owner.DeclaringSyntaxReferences.IsEmpty ||
            owner.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is not ClassDeclarationSyntax type ||
                !type.Modifiers.Any(SyntaxKind.PartialKeyword))) return false;
        for (var type = owner; type is not null; type = type.BaseType)
            if (!type.GetMembers(probe).IsEmpty) return false;
        return true;
    }

    internal Compilation PrepareCompilation(Compilation input, Func<Compilation> prepare)
    {
        if (inputCompilation is null)
        {
            inputCompilation = input;
            baseCompilation = prepare();
        }
        else if (!ReferenceEquals(inputCompilation, input))
        {
            Unsupported = true;
            return prepare();
        }
        return baseCompilation!;
    }

    internal WpfBindingValidationContext.Snapshot GetSnapshot(BindingContext context,
        string methodName, string parameters, string expression, string returnType)
    {
        var owner = context.NativeTemplateFactoryOwner ?? context.Document.ClassName;
        var fullOwner = string.IsNullOrEmpty(context.Document.ClassNamespace)
            ? owner : context.Document.ClassNamespace + "." + owner;
        var ownerType = context.Compilation.GetTypeByMetadataName(fullOwner);
        // Renaming a probe must not hide an existing reserved-name collision.
        if (!ReferenceEquals(baseCompilation, context.Compilation) ||
            ownerType?.GetMembers(methodName).Length > 0)
        {
            Unsupported = true;
            throw new WpfPendingBindingValidationException(this);
        }
        var key = new Query(fullOwner, methodName, parameters, expression, returnType);
        if (!requests.TryGetValue(key, out var request))
        {
            string unique;
            do { unique = methodName + "_Batch" + nextMethod++; }
            while (ownerType?.GetMembers(unique).Length > 0);
            request = new Request(WpfBindingValidationContext.Create(context, unique, parameters, expression, returnType));
            requests.Add(key, request);
        }
        return request.Snapshot ?? throw new WpfPendingBindingValidationException(this);
    }

    internal void RequireSerial()
    {
        Unsupported = true;
        throw new WpfPendingBindingValidationException(this);
    }

    internal bool CompletePending(CancellationToken cancellationToken)
    {
        var pending = requests.Values.Where(request => request.Snapshot is null).ToArray();
        var compilation = baseCompilation!.AddSyntaxTrees(pending.Select(request => request.Tree));
        foreach (var request in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = compilation.GetSemanticModel(request.Tree);
            var diagnostics = model.GetDiagnostics(cancellationToken: cancellationToken);
            // Error ownership can span partial declarations. Preserve the original
            // serial diagnostics rather than attempting to remap a failed batch.
            if (diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) return false;
            request.Snapshot = new(compilation, request.Tree, model, diagnostics);
        }
        return true;
    }

    private sealed record Query(string Owner, string Method, string Parameters, string Expression, string ReturnType);
    private sealed class Request(SyntaxTree tree)
    {
        internal SyntaxTree Tree { get; } = tree;
        internal WpfBindingValidationContext.Snapshot? Snapshot { get; set; }
    }
}

internal sealed class WpfPendingBindingValidationException(WpfBindingValidationSession session) : Exception
{
    internal WpfBindingValidationSession Session { get; } = session;
}
