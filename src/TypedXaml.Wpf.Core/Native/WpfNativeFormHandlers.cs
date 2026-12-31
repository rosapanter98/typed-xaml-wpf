using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.ExpressionSemantics;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal static class WpfNativeFormHandlers
{
    internal const string BindingKind = "FormHandler";
    internal const string Usage = "Use {tx:Handler MethodName} directly on Form.Validator, Form.SaveHandler, AutoCompleteBox.SuggestAsync or MultiSelectComboBox.SuggestAsync.";
    private static readonly MarkupExpressionParser Parser = new();

    internal static bool UsesHandler(XamlPropertyAssignment assignment, BindingContext context) =>
        assignment is { PropertyName: "Validator" or "SaveHandler", XmlNamespace: "" } &&
        WpfMarkupExtensionSemantics.IsMarkupAttribute(assignment.Value) && IsHandler(assignment.Value, context);

    internal static bool TryCapture(XamlObjectNode node, XamlPropertyAssignment assignment, BindingContext context,
        bool supportedTarget, ref List<XamlPropertyAssignment>? handlers)
    {
        // A leading space is a literal in WPF. Keep the expression parser
        // from treating an unqualified literal as a method or property.
        if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(assignment.Value))
        {
            var trimmed = assignment.Value.TrimStart();
            return trimmed.Length != assignment.Value.Length && IsHandler(trimmed, context);
        }
        var direct = IsHandler(assignment.Value, context);
        if (!direct && !ContainsNestedHandler(assignment.Value, context)) return false;
        if (context.NativePathQuery is { SupportsEditor39: false }) return true;
        if (!direct || !supportedTarget || !context.CompiledBindingsAllowed ||
            node is not { Condition: null, FactoryMethod: null } || !node.ConstructorArguments.IsDefaultOrEmpty ||
            assignment is not { XmlNamespace: "", IsAttached: false, Condition: null })
        {
            Report(assignment, context, Usage);
            return true;
        }
        (handlers ??= new()).Add(assignment);
        return true;
    }

    private static bool IsHandler(string value, BindingContext context) =>
        MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(value, out var inner) &&
        XamlMarkupArgumentSemantics.TryParseHead(inner, out var name, out _) &&
        (name == "Handler" && WpfMarkupExtensionSemantics.IsImplicitExtension(name, value, context) ||
         XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) &&
         local == "Handler" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri));

    private static bool ContainsNestedHandler(string value, BindingContext context)
    {
        if (value.IndexOf(context.ImplicitExtensions ? "Handler" : ":Handler", StringComparison.Ordinal) < 0 ||
            !Parser.TryParseMarkupExtension(value, out var markup))
            return false;
        foreach (var argument in markup.Arguments)
        {
            var raw = (argument.RawValue ?? argument.Value).Trim();
            if (XamlQuotedValueSemantics.IsWrapped(raw) || raw.StartsWith("{}", StringComparison.Ordinal)) continue;
            if (IsHandler(raw, context) || ContainsNestedHandler(raw, context)) return true;
        }
        return false;
    }

    internal static ResolvedPropertyAssignment? Bind(XamlPropertyAssignment assignment, INamedTypeSymbol form,
        BindingContext context, INamedTypeSymbol? draft, WpfNativeSuggestions? suggestions = null)
    {
        if (!Parser.TryParseMarkupExtension(assignment.Value.Trim(), out var markup) ||
            markup.Arguments.Length != 1 || markup.Arguments[0].IsNamed)
        {
            Report(assignment, context, Usage);
            return null;
        }
        var raw = (markup.Arguments[0].RawValue ?? markup.Arguments[0].Value).Trim();
        var token = XamlQuotedValueSemantics.TrimAndUnquote(raw).Trim();
        var name = token.StartsWith("@", StringComparison.Ordinal) ? token.Substring(1) : token;
        ResolvedPropertyAssignment? Fail(string message)
        {
            var start = assignment.Value.LastIndexOf(token, StringComparison.Ordinal);
            Report(assignment, context, message, start >= 0 && token.Length > 0 ? new TextSpan(start, token.Length) : null);
            return null;
        }
        if (!SyntaxFacts.IsValidIdentifier(name))
            return Fail("tx:Handler requires a method name without parentheses, arguments or a receiver.");
        if (context.DataType is not { IsReferenceType: true } model || WpfBindingPathValidator.IsRuntimeShaped(model))
            return Fail("tx:Handler requires a typed outer DataContext. Declare the view model with x:DataType.");
        if (suggestions is not null)
            return suggestions.BindProvider(context, assignment, model, raw, token, name, Fail);
        if (draft is not { IsReferenceType: true } || WpfBindingPathValidator.IsRuntimeShaped(draft))
            return Fail("tx:Handler requires Edit=\"{tx:Bind Draft}\" with a statically known draft type on the same Form.");

        var compilation = context.Compilation;
        var validator = assignment.PropertyName == "Validator";
        var payload = form.ContainingAssembly.GetTypeByMetadataName("TypedXaml.Wpf.Controls." +
            (validator ? "FormError" : "FormSaveResult"));
        if (payload is null ||
            compilation.GetTypeByMetadataName("System.Threading.CancellationToken") is not { } cancellation ||
            compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1") is not { } task ||
            compilation.GetTypeByMetadataName("System.Func`3") is not { } func)
            return Fail("tx:Handler requires the TypedXaml.Wpf.Controls form validation and save APIs.");
        var result = validator ? compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T).Construct(payload) : payload;
        var returns = task.Construct(result);
        var propertyType = func.Construct(compilation.GetSpecialType(SpecialType.System_Object), cancellation, returns);
        if (TypeMemberFinder.FindProperty(form, assignment.PropertyName) is not
                { IsStatic: false, SetMethod.DeclaredAccessibility: Accessibility.Public } property ||
            !SymbolEqualityComparer.Default.Equals(property.Type, propertyType))
            return Fail($"Form.{assignment.PropertyName} requires a compatible TypedXaml.Wpf.Controls package.");

        var modelName = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var draftName = draft.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var resultName = result.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        static string Invocation(string method) => "__model." + CodeGenUtilities.EscapeIdentifier(method) + "(__draft, __token)";

        // Resolve the call in the generated view. A legal conversion to a
        // broader overload must not silently weaken the typed draft contract.
        IMethodSymbol? Resolve(string method, out bool ambiguous)
        {
            var proof = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateFormHandler",
                modelName + " __model, " + draftName + " __draft, global::System.Threading.CancellationToken __token",
                Invocation(method), returns.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
            ambiguous = proof.Diagnostics.Any(d => d.Id == "CS0121");
            if (proof.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return null;
            var declaration = proof.Tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
            var wrapper = proof.Model.GetDeclaredSymbol(declaration)!;
            var symbol = proof.Model.GetSymbolInfo(declaration.ExpressionBody!.Expression);
            return symbol.Symbol is IMethodSymbol called &&
                Matches(called, wrapper.Parameters[1].Type, wrapper.Parameters[2].Type, wrapper.ReturnType) ? called : null;
        }

        if (context.NativePathQuery is { ProbeMember: { } probe, Members: { } members } query)
        {
            if (token != probe) return null;
            var candidates = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(model).SelectMany(type => type.GetMembers())
                .Where(member => member.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase));
            foreach (var group in candidates.GroupBy(member => member.Name, StringComparer.Ordinal))
            {
                var candidate = group.OfType<IMethodSymbol>().FirstOrDefault(method => Matches(method, draft, cancellation, returns) &&
                    compilation.IsSymbolAccessibleWithin(method, compilation.Assembly, model));
                if (candidate is null) continue;
                // Most names can be offered directly. Check overloads, hidden base
                // methods and conflicting interface members with the actual call.
                if ((group.Skip(1).Any() || !candidate.GetAttributes().IsEmpty) && Resolve(group.Key, out _) is null) continue;
                members.Add(CodeGenUtilities.EscapeIdentifier(group.Key));
            }
            return null;
        }

        if (Resolve(name, out var ambiguous) is not { } called)
        {
            var reason = ambiguous ? " is ambiguous." : " is not a compatible handler.";
            var expected = validator ? "Task<IEnumerable<FormError>>" : "Task<FormSaveResult>";
            return Fail($"'{token}'{reason} Form.{assignment.PropertyName} requires an accessible public or internal instance " +
                $"method {expected} {token}({draft.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}, CancellationToken) on {model.Name}.");
        }
        context.NativePathQuery?.RecordHandler?.Invoke(assignment, raw, called);
        var factory = "new global::System.Func<object, global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task<" +
            resultName + ">>((__value, __token) => __value is " + draftName + " __draft ? " + Invocation(name) +
            " : throw new global::System.InvalidOperationException(\"The form draft no longer matches its handler.\"))";
        var expression = ProjectOwner(context.Document, "__owner => __owner is " + modelName + " __model ? " + factory + " : null");
        return new ResolvedPropertyAssignment(assignment.PropertyName, expression, null, null, assignment.Line, assignment.Column,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null, BindingKind: BindingKind));
    }

    private static bool Matches(IMethodSymbol method, ITypeSymbol draft, ITypeSymbol cancellation, ITypeSymbol returns) =>
        method is { IsStatic: false, IsGenericMethod: false, MethodKind: MethodKind.Ordinary, CanBeReferencedByName: true,
            DeclaredAccessibility: Accessibility.Public or Accessibility.Internal, ReturnsByRef: false, ReturnsByRefReadonly: false,
            Parameters.Length: 2 } &&
        method.Parameters.All(p => p.RefKind == RefKind.None && !p.IsParams) &&
        SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, draft) &&
        SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, cancellation) &&
        SymbolEqualityComparer.Default.Equals(method.ReturnType, returns);

    private static void Report(XamlPropertyAssignment assignment, BindingContext context, string message, TextSpan? span = null)
    {
        var diagnostic = new DiagnosticInfo(WpfNativeEventCalls.DiagnosticId, message, context.Document.FilePath,
            assignment.Line, assignment.Column, true);
        context.Diagnostics.Add(diagnostic);
        context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, span ?? new TextSpan(0, assignment.Value.Length));
    }

    private static string Helper(XamlDocumentModel document) => "__WXSG_FormHandler_" + WpfNativeBindingCompiler.Identity(document);

    internal static string ProjectOwner(XamlDocumentModel document, string projection, IReadOnlyList<string>? options = null) =>
        "new global::System.Windows.Data.Binding { " + WpfExpressionPaths.SelfSource +
        ", Path = new global::System.Windows.PropertyPath(global::System.Windows.FrameworkElement.DataContextProperty)" +
        ", Mode = global::System.Windows.Data.BindingMode.OneWay, Converter = new " + Helper(document) + "(" + projection + ")" +
        (options is { Count: > 0 } ? ", " + string.Join(", ", options) : "") + " }";

    internal static void EmitHelpers(StringBuilder builder, string indent, XamlDocumentModel document)
    {
        var name = Helper(document);
        var helper = $$"""
            private sealed class {{name}} : global::System.Windows.Data.IValueConverter
            {
                private readonly global::System.Func<object, object> project;

                internal {{name}}(global::System.Func<object, object> project)
                {
                    this.project = project;
                }

                public object Convert(object value, global::System.Type type, object parameter, global::System.Globalization.CultureInfo culture)
                    => project(value);

                public object ConvertBack(object value, global::System.Type type, object parameter, global::System.Globalization.CultureInfo culture)
                    => global::System.Windows.Data.Binding.DoNothing;
            }
            """;
        builder.AppendLine();
        foreach (var line in helper.Split('\n')) builder.Append(indent).AppendLine(line.TrimEnd('\r'));
    }
}
