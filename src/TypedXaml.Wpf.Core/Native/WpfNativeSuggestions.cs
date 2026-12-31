using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Resolves search paths and selection against the list or the provider's result type.</summary>
internal sealed class WpfNativeSuggestions(XamlObjectNode node, INamedTypeSymbol target)
{
    internal const string DisplayKind = "SuggestionDisplay";
    private WpfCompiledBinding.BoundValueType? source;
    private WpfCompiledBinding.BoundValueType? selected;
    private INamedTypeSymbol? providerItem;

    internal Action<WpfCompiledBinding.BoundValueType>? Capture(XamlPropertyAssignment assignment, BindingContext context)
    {
        if (assignment is not { XmlNamespace: "", Condition: null, IsAttached: false } ||
            !WpfCompiledBinding.IsDirectMarker(assignment.Value, context)) return null;
        return assignment.PropertyName switch
        {
            "ItemsSource" => value => source = value,
            "SelectedItems" or "SelectedItem" => value => selected = value,
            _ => null
        };
    }

    internal void Bind(BindingContext context, XamlPropertyAssignment? handler,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool designer)
    {
        // The provider owns the result type, even if an ItemsSource binding is
        // also present. Never infer it from an untyped delegate or converter.
        INamedTypeSymbol? item;
        if (handler != null)
        {
            if (WpfNativeFormHandlers.Bind(handler, target, context, null, this) is { } binding)
                bindings.Add(binding);
            item = providerItem;
        }
        else
        {
            if (source is not { } list || Attribute("SuggestAsync") != null ||
                node.PropertyElements.Any(p => p.PropertyName.EndsWith(".SuggestAsync", StringComparison.Ordinal)))
                return;
            item = ItemType(list, context);
        }
        if (item == null || WpfBindingPathValidator.IsRuntimeShaped(item)) return;
        ValidateSelection(item, context);
        if (Attribute("DisplayMemberPath") is not { } display || display.Value.Length == 0 ||
            !WpfBindingPathValidator.TryParseSimplePath(display.Value, out var segments)) return;

        var path = new StringBuilder();
        var receiver = item;
        var offset = 0;
        var typeName = item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        path.Append("__item => { if (!(__item is ").Append(typeName).Append(" __v0)) return null; ");
        for (var i = 0; i < segments.Length; ++i)
        {
            if (WpfBindingPathValidator.IsRuntimeShaped(receiver)) return;
            var member = segments[i].MemberName;
            if (context.NativePathQuery is { ProbeMember: { } probe, Members: { } members } query && member == probe)
            {
                foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiver))
                foreach (var candidate in type.GetMembers().OfType<IPropertySymbol>())
                    if (candidate.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                        Readable(TypeMemberFinder.FindProperty(receiver, candidate.Name))) members.Add(candidate.Name);
                return;
            }
            var property = TypeMemberFinder.FindProperty(receiver, member);
            var span = new TextSpan(offset, member.Length);
            if (property == null || !Readable(property))
            {
                var diagnostic = WpfCompiledBinding.Report(context, display.Line, display.Column,
                    $"DisplayMemberPath '{display.Value}': '{member}' is not a readable property on '{receiver.ToDisplayString()}'.");
                context.RecordAttributeValueSpan?.Invoke(diagnostic, display, span);
                return;
            }
            context.NativePathQuery?.RecordLiteralProperty?.Invoke(display, span, property);
            offset += member.Length + 1;
            if (!WpfCompiledBinding.HasUnambiguousPropertyIdentity(receiver, property) ||
                property.Type is not INamedTypeSymbol next || property.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute")) return;

            // Preserve descriptor semantics for derived items that can hide a member
            // or advertise their own runtime shape. Read every getter only once.
            if (i > 0 && receiver.IsReferenceType)
                path.Append("if (__v").Append(i).Append(" is null) return \"\"; ");
            if (!receiver.IsSealed)
                path.Append("if (((object)__v").Append(i).Append(").GetType() != typeof(")
                    .Append(receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(")) return null; ");
            path.Append("var __v").Append(i + 1).Append(" = __v").Append(i).Append(".@").Append(member).Append("; ");
            receiver = next;
        }
        if (designer || context.NativePathQuery != null || Attribute("CompiledDisplayMember") != null ||
            node.PropertyElements.Any(p => p.PropertyName.EndsWith(".CompiledDisplayMember", StringComparison.Ordinal)) ||
            TypeMemberFinder.FindProperty(target, "CompiledDisplayMember") is not
                { Type.Name: "SuggestionDisplay", SetMethod.DeclaredAccessibility: Accessibility.Public }) return;
        path.Append("return ((object)__v").Append(segments.Length).Append(")?.ToString() ?? \"\"; }");
        var expression = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode.OneTime, " +
            "Source = new global::TypedXaml.Wpf.Controls.SuggestionDisplay(" +
            SymbolDisplay.FormatLiteral(display.Value, quote: true) + ", " + path + ") }";
        bindings.Add(new ResolvedPropertyAssignment("CompiledDisplayMember", expression, null, null,
            display.Line, display.Column, ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null, BindingKind: DisplayKind)));
    }

    private static bool Readable(IPropertySymbol? property) => property is { CanBeReferencedByName: true } &&
        WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false);

    private XamlPropertyAssignment? Attribute(string property) =>
        node.PropertyAssignments.FirstOrDefault(a => a.PropertyName == property &&
            a is { XmlNamespace: "", Condition: null, IsAttached: false });

    private static INamedTypeSymbol? ItemType(WpfCompiledBinding.BoundValueType list, BindingContext context)
    {
        if (list.Type is INamedTypeSymbol named && named.AllInterfaces.Prepend(named).Any(i =>
                i.ToDisplayString() is "System.ComponentModel.ICollectionView" or "System.ComponentModel.IListSource" or
                    "System.ComponentModel.ITypedList")) return null;
        var item = WpfNativeItemsSourceType.GetItemType(list.Type, list.Compilation);
        return item != null && WpfValidationTargetTypes.TryMap(item, list.Compilation, context.Compilation, out var mapped)
            ? mapped as INamedTypeSymbol : null;
    }

    private void ValidateSelection(INamedTypeSymbol item, BindingContext context)
    {
        if (selected is not { } selection || context.Compilation is not CSharpCompilation compilation) return;
        var multiple = target.Name == "MultiSelectComboBox";
        var attribute = Attribute(multiple ? "SelectedItems" : "SelectedItem");
        if (attribute == null) return;
        var destination = multiple ? ItemType(selection, context) :
            WpfValidationTargetTypes.TryMap(selection.Type, selection.Compilation, compilation, out var mapped)
                ? mapped as INamedTypeSymbol : null;
        if (multiple && destination?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            destination = destination.TypeArguments[0] as INamedTypeSymbol;
        if (destination == null || WpfBindingPathValidator.IsRuntimeShaped(destination)) return;
        if (!multiple && selection.ReadOnlyBinding &&
            compilation.ClassifyConversion(destination, item) is { IsImplicit: true, IsReference: true }) return;
        var conversion = compilation.ClassifyConversion(item, destination);
        // Adding to IList passes the original boxed item to the collection. Numeric,
        // user-defined and WPF binding conversions do not run on this path.
        if (multiple
            ? conversion.IsIdentity || conversion.IsBoxing || conversion.IsImplicit && conversion.IsReference
            : conversion.IsImplicit || WpfBindingTargetCompatibility.HasRuntimeConversion(item) ||
                WpfBindingTargetCompatibility.HasRuntimeConversion(destination)) return;
        var diagnostic = new DiagnosticInfo("TX0248",
            $"{target.Name}.{attribute.PropertyName} cannot accept a '{item.ToDisplayString()}' suggestion " +
            $"as '{destination.ToDisplayString()}'. Bind a compatible selection type.",
            context.Document.FilePath, attribute.Line, attribute.Column, IsError: true);
        context.Diagnostics.Add(diagnostic);
        context.RecordAttributeValueSpan?.Invoke(diagnostic, attribute, new TextSpan(0, attribute.Value.Length));
    }

    internal ResolvedPropertyAssignment? BindProvider(BindingContext context, XamlPropertyAssignment assignment,
        INamedTypeSymbol model, string raw, string token, string name, Func<string, ResolvedPropertyAssignment?> fail)
    {
        var compilation = context.Compilation;
        if (compilation.GetTypeByMetadataName("System.Threading.CancellationToken") is not { } cancellation ||
            compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1") is not { } task ||
            compilation.GetTypeByMetadataName("System.Func`3") is not { } func ||
            TypeMemberFinder.FindProperty(target, assignment.PropertyName) is not
                { IsStatic: false, SetMethod.DeclaredAccessibility: Accessibility.Public } property ||
            !SymbolEqualityComparer.Default.Equals(property.Type, func.Construct(
                compilation.GetSpecialType(SpecialType.System_String), cancellation,
                task.Construct(compilation.GetSpecialType(SpecialType.System_Collections_IEnumerable)))))
            return fail($"{target.Name}.SuggestAsync requires a compatible TypedXaml.Wpf.Controls package.");

        var modelName = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        static string Invocation(string method) => "__model." + CodeGenUtilities.EscapeIdentifier(method) + "(__query, __token)";

        IMethodSymbol? Resolve(string methodName, out INamedTypeSymbol? item)
        {
            item = null;
            var proof = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateSuggestionHandler",
                modelName + " __model, string __query, global::System.Threading.CancellationToken __token", Invocation(methodName));
            if (proof.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return null;
            var wrapper = proof.Tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
            if (proof.Model.GetSymbolInfo(wrapper.ExpressionBody!.Expression).Symbol is not IMethodSymbol method ||
                ResultItem(method, proof.Compilation) is not { } result ||
                !WpfValidationTargetTypes.TryMap(result, proof.Compilation, compilation, out var mapped)) return null;
            item = mapped as INamedTypeSymbol;
            return method;
        }

        if (context.NativePathQuery is { ProbeMember: { } probe, Members: { } members } query && token == probe)
        {
            var candidates = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(model).SelectMany(t => t.GetMembers())
                .Where(m => m.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase));
            foreach (var group in candidates.GroupBy(m => m.Name, StringComparer.Ordinal))
            {
                var candidate = group.OfType<IMethodSymbol>().FirstOrDefault(m => ResultItem(m, compilation) != null &&
                    compilation.IsSymbolAccessibleWithin(m, compilation.Assembly, model));
                if (candidate != null && Resolve(group.Key, out _) != null)
                    members.Add(CodeGenUtilities.EscapeIdentifier(group.Key));
            }
            return null;
        }
        if (Resolve(name, out providerItem) is not { } called)
            return fail($"{target.Name}.SuggestAsync requires an accessible instance method " +
                $"Task<IEnumerable<T>> {token}(string query, CancellationToken token) on {model.Name}. " +
                "A task returning a typed list or array is also supported.");
        context.NativePathQuery?.RecordHandler?.Invoke(assignment, raw, called);
        var factory = "new global::System.Func<string, global::System.Threading.CancellationToken, " +
            "global::System.Threading.Tasks.Task<global::System.Collections.IEnumerable>>" +
            "(async (__query, __token) => await " + Invocation(name) + ")";
        var expression = WpfNativeFormHandlers.ProjectOwner(context.Document,
            "__owner => __owner is " + modelName + " __model ? " + factory + " : null");
        return new ResolvedPropertyAssignment(assignment.PropertyName, expression, null, null, assignment.Line, assignment.Column,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null, BindingKind: WpfNativeFormHandlers.BindingKind));
    }

    private static INamedTypeSymbol? ResultItem(IMethodSymbol method, Compilation compilation)
    {
        if (method is not { IsStatic: false, IsGenericMethod: false, MethodKind: MethodKind.Ordinary,
                DeclaredAccessibility: Accessibility.Public or Accessibility.Internal, CanBeReferencedByName: true,
                ReturnsByRef: false, ReturnsByRefReadonly: false, Parameters.Length: 2, ReturnType: INamedTypeSymbol task } ||
            method.Parameters.Any(p => p.RefKind != RefKind.None || p.IsParams) ||
            method.Parameters[0].Type.SpecialType != SpecialType.System_String ||
            !SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type,
                compilation.GetTypeByMetadataName("System.Threading.CancellationToken")) ||
            !SymbolEqualityComparer.Default.Equals(task.OriginalDefinition,
                compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1")) ||
            !task.TypeArguments[0].AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return null;
        return WpfNativeItemsSourceType.GetItemType(task.TypeArguments[0], compilation);
    }
}
