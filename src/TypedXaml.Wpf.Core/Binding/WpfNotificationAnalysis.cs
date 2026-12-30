using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Emission;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Binding;

// Gather consumers during lowering. A direct expression may need its dependency
// proof early, but diagnostics are emitted only after the page validates.
internal sealed class WpfNotificationAnalysis
{
    private const string Toolkit = "CommunityToolkit.Mvvm";
    private const string Components = Toolkit + ".ComponentModel.";
    private readonly Compilation compilation;
    private readonly CancellationToken cancellation;
    private readonly List<Use> uses = new();
    private readonly Dictionary<SyntaxTree, SemanticModel> models = new();
    private readonly Dictionary<ISymbol, bool> customNotifications = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<(SyntaxTree, TextSpan, bool), Dependencies?> dependencies = new();

    private sealed record Use(XamlPropertyAssignment Assignment, SyntaxReference Declaration,
        ITypeSymbol Receiver, TextSpan? Span, HashSet<string>? Observed, bool Preserved);
    private sealed record Input(ISymbol Declaration, string Name, HashSet<string> Announces);
    private sealed record Dependencies(IPropertySymbol Property, List<Input> Inputs);

    internal WpfNotificationAnalysis(Compilation compilation, CancellationToken cancellation)
    {
        this.compilation = compilation;
        this.cancellation = cancellation;
    }

    private sealed record Support(bool Available);
    private static readonly ConditionalWeakTable<Compilation, Support> Availability = new();

    internal static bool Supports(Compilation compilation) =>
        Availability.GetValue(compilation, static input => new Support(input.ReferencedAssemblyNames.Any(name => name.Name == Toolkit) &&
            input.GetTypeByMetadataName(Components + "ObservablePropertyAttribute")?.ContainingAssembly.Name == Toolkit)).Available;

    private SyntaxReference? Declaration(IPropertySymbol property) =>
        property is { IsIndexer: false, IsStatic: false, IsVirtual: false, IsOverride: false } &&
        property.DeclaringSyntaxReferences is { Length: 1 } declarations &&
        property.ContainingAssembly.Identity.Equals(compilation.Assembly.Identity) ? declarations[0] : null;

    internal void Observe(XamlPropertyAssignment assignment, IPropertySymbol property, ITypeSymbol receiver,
        TextSpan? span = null, HashSet<string>? observed = null, bool preserved = false)
    {
        if (property.SetMethod is null && Declaration(property) is { } declaration)
            uses.Add(new(assignment, declaration, receiver, span, observed, preserved));
    }

    // In 'IsLive ? Total : Quantity', Total can actually rely on Quantity's
    // notification in the inactive arm. Keep all routes for this expression.
    internal static bool NeedsAllInputs(BindingContext context, List<WpfExpressionPaths.ObservedPath> paths,
        WpfDirectExpressionBranches branches)
    {
        var analysis = context.Notifications;
        foreach (var path in paths)
        {
            if (path.Properties.Count != 1) continue;
            var property = path.Properties[0];
            if (property.SetMethod?.DeclaredAccessibility == Accessibility.Public) continue;
            if (!paths.Any(other => other.Properties.Count == 1 && branches.CouldMiss(property.Name, other.Properties[0].Name)))
                continue;
            // Projects without the Toolkit don't run TX0247. They can still
            // use a sibling notification to refresh a hand-written getter.
            analysis ??= new WpfNotificationAnalysis(context.Compilation, default);
            if (analysis.Declaration(property) is not { } declaration ||
                analysis.Resolve(declaration, includeOrdinaryInputs: true) is not { } resolved)
            {
                // An opaque getter (including a partial definition without its body)
                // may depend on any input. Keep its existing wake-ups without claiming
                // an unproven dependency or suggesting a C# edit.
                if (paths.Any(other =>
                    other.Properties.Count == 1 && CouldLoseNotification(property.Name, other.Properties[0])))
                    return true;
                continue;
            }
            var name = resolved.Property.Name;
            foreach (var input in resolved.Inputs)
                if (!input.Announces.Contains(name) &&
                    input.Announces.Any(announcement => branches.CouldMiss(name, announcement))) return true;
        }
        return false;

        bool CouldLoseNotification(string target, IPropertySymbol sibling)
        {
            if (!branches.CouldMiss(target, sibling.Name)) return false;
            return sibling.SetMethod is null || sibling.DeclaringSyntaxReferences is not { Length: 1 } references ||
                analysis!.Resolve(references[0]) is not { Inputs.Count: 1 } source || !source.Inputs[0].Announces.Contains(target);
        }
    }

    internal void ObserveExpression(XamlPropertyAssignment assignment, INamedTypeSymbol? model,
        List<WpfExpressionPaths.ObservedPath> paths, WpfDirectExpressionBranches? preserved = null)
    {
        if (!paths.Any(path => path.Properties.Any(property =>
                property.SetMethod is null && !property.DeclaringSyntaxReferences.IsEmpty))) return;
        // Paths already have unique roots and unambiguous property names. Index sibling
        // reads once so Left.Total cannot be kept alive by a read of Right.Quantity.
        Dictionary<string, HashSet<string>>? siblings = null;
        if (paths.Count > 1)
        {
            siblings = new(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                var prefix = path.Root;
                foreach (var property in path.Properties)
                {
                    if (!siblings.TryGetValue(prefix, out var names)) siblings.Add(prefix, names = new(StringComparer.Ordinal));
                    names.Add(property.Name);
                    prefix += "." + property.Name;
                }
            }
        }
        foreach (var path in paths)
        {
            var prefix = path.Root;
            for (var i = 0; i < path.Properties.Count; i++)
            {
                var property = path.Properties[i];
                var receiver = i > 0 ? path.Properties[i - 1].Type :
                    path.Root == "__context" && model is not null ? model : property.ContainingType;
                var observed = siblings?[prefix];
                if (i == 0 && observed is not null && preserved is not null)
                {
                    // The predicate is always observed. A sibling exclusive to the other
                    // arm cannot be relied on to wake a computed property in this arm.
                    observed = new HashSet<string>(observed, StringComparer.Ordinal);
                    observed.RemoveWhere(other => preserved.CouldMiss(property.Name, other));
                }
                Observe(assignment, property, receiver, observed: observed, preserved: preserved is not null);
                if (siblings is not null) prefix += "." + property.Name;
            }
        }
    }

    internal void Report(BindingContext context)
    {
        var reported = new HashSet<(int Line, int Column, ISymbol Source, IPropertySymbol Target)>();
        foreach (var use in uses)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Resolve(use.Declaration) is not { } resolved) continue;
            var target = resolved.Property;
            foreach (var input in resolved.Inputs)
            {
                var assignment = use.Assignment;
                if (input.Announces.Contains(target.Name) || use.Observed is { } other && input.Announces.Overlaps(other) ||
                    !SymbolEqualityComparer.Default.Equals(input.Declaration.ContainingType, target.ContainingType) ||
                    HasCustomNotifications(use.Receiver) || HasHook(input) ||
                    !reported.Add((assignment.Line, assignment.Column, input.Declaration, target))) continue;
                var detail = use.Preserved
                    ? $"Changing '{input.Name}' does not announce '{target.Name}'. This expression keeps all inputs active."
                    : $"Changing '{input.Name}' may leave '{target.Name}' stale.";
                var diagnostic = new DiagnosticInfo("TX0247",
                    $"{detail} Add [NotifyPropertyChangedFor(nameof({CodeGenUtilities.EscapeIdentifier(target.Name)}))] to '{input.Declaration.Name}'.",
                    context.Document.FilePath, assignment.Line, assignment.Column, IsError: false);
                context.Diagnostics.Add(diagnostic);
                context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, use.Span ?? new TextSpan(0, assignment.Value.Length));
                context.NativePathQuery?.RecordMissingNotification?.Invoke(assignment.Line, assignment.Column, input.Declaration, target);
            }
        }
    }

    // Validation snapshots have their own source symbols. Rebind on the original
    // declaration to share results and give the editor the user's C# symbols.
    private Dependencies? Resolve(SyntaxReference declaration, bool includeOrdinaryInputs = false)
    {
        var key = (declaration.SyntaxTree, declaration.Span, includeOrdinaryInputs);
        if (dependencies.TryGetValue(key, out var result)) return result;
        if (!compilation.ContainsSyntaxTree(declaration.SyntaxTree) ||
            declaration.GetSyntax(cancellation) is not PropertyDeclarationSyntax syntax ||
            Model(syntax).GetDeclaredSymbol(syntax, cancellation) is not IPropertySymbol property)
            return dependencies[key] = null;
        var inputs = new List<Input>();
        return dependencies[key] = Collect(property, new HashSet<ISymbol>(SymbolEqualityComparer.Default), inputs, includeOrdinaryInputs)
            ? new Dependencies(property, inputs) : null;
    }

    private SemanticModel Model(SyntaxNode node)
    {
        if (!models.TryGetValue(node.SyntaxTree, out var model))
            models.Add(node.SyntaxTree, model = compilation.GetSemanticModel(node.SyntaxTree));
        return model;
    }

    // Only prove simple, same-instance reads. A call, foreign receiver, user-defined
    // operator, or opaque getter invalidates the proof for the entire computed value.
    private bool Collect(IPropertySymbol property, HashSet<ISymbol> visited, List<Input> inputs, bool includeOrdinaryInputs)
    {
        if (!visited.Add(property)) return true;
        if (visited.Count > 64 || property.IsVirtual || property.IsOverride ||
            property.DeclaringSyntaxReferences is not { Length: 1 } declarations ||
            declarations[0].GetSyntax(cancellation) is not PropertyDeclarationSyntax syntax) return false;
        var getter = syntax.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        var body = syntax.ExpressionBody?.Expression ?? getter?.ExpressionBody?.Expression ??
            (getter?.Body?.Statements is { Count: 1 } statements && statements[0] is ReturnStatementSyntax result ? result.Expression : null);
        // A hand-written getter can depend on an intermediate calculated
        // property whose own notification is its only wake-up. Keep its name
        // as well as the leaf inputs. TX0247 itself needs just Toolkit leaves.
        if (includeOrdinaryInputs && property.SetMethod?.DeclaredAccessibility != Accessibility.Public)
        {
            if (visited.Count > 1)
                inputs.Add(new(property, property.Name, new HashSet<string>(StringComparer.Ordinal) { property.Name }));
        }
        else if (property.SetMethod is not null)
        {
            ISymbol? source = null;
            if (syntax.Modifiers.Any(SyntaxKind.PartialKeyword) && body is null)
                source = property;
            else if (body is not null && property.GetAttributes().Any(attribute =>
                attribute.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
                attribute.ConstructorArguments.FirstOrDefault().Value is string generator &&
                generator == Toolkit + ".SourceGenerators.ObservablePropertyGenerator") &&
                Model(body).GetSymbolInfo(body, cancellation).Symbol is IFieldSymbol field &&
                SymbolEqualityComparer.Default.Equals(field.ContainingType, property.ContainingType))
                source = field;
            if (source is null || !source.GetAttributes().Any(a => IsToolkit(a, "ObservablePropertyAttribute")))
            {
                if (!includeOrdinaryInputs) return false;
                // Preserve an existing input route without inventing a
                // notification contract or suggesting a Toolkit attribute.
                inputs.Add(new(property, property.Name, new HashSet<string>(StringComparer.Ordinal) { property.Name }));
                return true;
            }
            var announces = new HashSet<string>(StringComparer.Ordinal) { property.Name };
            foreach (var attribute in source.GetAttributes().Where(a => IsToolkit(a, "NotifyPropertyChangedForAttribute")))
            foreach (var argument in attribute.ConstructorArguments)
                AddNames(announces, argument);
            inputs.Add(new(source, property.Name, announces));
            return true;
        }
        if (body is null)
            return !property.IsAbstract && !syntax.Modifiers.Any(SyntaxKind.PartialKeyword) &&
                getter is { Body: null } && getter.SemicolonToken.IsKind(SyntaxKind.SemicolonToken);
        if (Model(body).GetOperation(body, cancellation) is not { } operation) return false;
        foreach (var node in operation.DescendantsAndSelf())
        {
            switch (node)
            {
                case IPropertyReferenceOperation { Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } } read:
                    if (!Collect(read.Property, visited, inputs, includeOrdinaryInputs)) return false;
                    break;
                case IInstanceReferenceOperation or ILiteralOperation or IParenthesizedOperation or IConditionalOperation or
                    ICoalesceOperation or IDefaultValueOperation or IInterpolatedStringOperation or IInterpolatedStringTextOperation or
                    IInterpolationOperation or IFieldReferenceOperation { Field.IsConst: true } or IArgumentOperation or
                    IBinaryOperation { OperatorMethod: null } or IUnaryOperation { OperatorMethod: null } or
                    IConversionOperation { OperatorMethod: null } or IIsPatternOperation or IConstantPatternOperation or
                    IRelationalPatternOperation or INegatedPatternOperation or IBinaryPatternOperation or
                    IInvocationOperation { TargetMethod: { ContainingType.SpecialType: SpecialType.System_String,
                        Name: "IsNullOrEmpty" or "IsNullOrWhiteSpace" } }:
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    private static bool IsToolkit(AttributeData attribute, string name) =>
        attribute.AttributeClass is { ContainingAssembly.Name: Toolkit } type && type.ToDisplayString() == Components + name;

    private static void AddNames(HashSet<string> names, TypedConstant argument)
    {
        if (argument.Kind == TypedConstantKind.Array)
        {
            if (!argument.IsNull)
                foreach (var value in argument.Values) AddNames(names, value);
        }
        else if (argument.Value is string name) names.Add(name);
    }

    private static bool HasHook(Input input)
    {
        var owner = input.Declaration.ContainingType;
        return Implemented("On" + input.Name + "Changed") || Implemented("On" + input.Name + "Changing");

        bool Implemented(string name) => owner.GetMembers(name).OfType<IMethodSymbol>()
            .Any(method => !method.IsPartialDefinition || method.PartialImplementationPart is not null);
    }

    private bool HasCustomNotifications(ITypeSymbol receiver)
    {
        if (customNotifications.TryGetValue(receiver, out var result)) return result;
        for (var type = receiver as INamedTypeSymbol; type is not null && type.DeclaringSyntaxReferences.Length != 0; type = type.BaseType)
        {
            if (type.GetMembers("OnPropertyChanged").Length != 0 || type.GetMembers("OnPropertyChanging").Length != 0 ||
                type.DeclaringSyntaxReferences.Any(declaration => declaration.GetSyntax(cancellation).DescendantNodes()
                    .OfType<AssignmentExpressionSyntax>().Any(a => a.IsKind(SyntaxKind.AddAssignmentExpression) &&
                        (a.Left is IdentifierNameSyntax { Identifier.ValueText: "PropertyChanged" or "PropertyChanging" } ||
                         a.Left is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax,
                             Name.Identifier.ValueText: "PropertyChanged" or "PropertyChanging" }))))
                return customNotifications[receiver] = true;
        }
        return customNotifications[receiver] = false;
    }
}
