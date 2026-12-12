using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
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
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Emission;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed class WpfNativeEventCalls
{
    internal const string DiagnosticId = "TX0233";
    private static readonly MarkupExpressionParser Parser = new();
    private readonly Dictionary<(int Line, int Column), Call> calls = new();
    private readonly HashSet<XamlObjectNode> guardedReceivers = new();

    internal bool HasGuard(int line, int column) =>
        calls.TryGetValue((line, column), out var call) && call.Guard is not null;

    internal bool TryBind(XamlObjectNode node, INamedTypeSymbol? receiver, XamlPropertyAssignment assignment,
        BindingContext context, bool supportedScope, out string? handler, out string? guardBinding)
    {
        handler = guardBinding = null;
        if (!IsCall(assignment.Value, context))
        {
            if (!ContainsCall(assignment.Value, context)) return false;
            Report(context, assignment, "Use tx:Call directly on a WPF event or Command attribute.");
            return true;
        }

        if (!supportedScope || receiver is null || node.FactoryMethod is not null ||
            assignment is not { IsAttached: false, XmlNamespace: "", Condition: null } ||
            ReadReceiver(receiver, context) is not { } viewType)
        {
            Report(context, assignment, "tx:Call requires a direct event on a FrameworkElement or FrameworkContentElement in a class-backed Native view.");
            return true;
        }

        var owner = context.Compilation.GetTypeByMetadataName(context.Document.ClassFullName!);
        var member = WpfNativeEventReceiverCollector.FindEvent(receiver, assignment.PropertyName);
        if (owner is null || member is not { IsStatic: false, AddMethod.DeclaredAccessibility: Accessibility.Public,
                Type: INamedTypeSymbol { DelegateInvokeMethod: { ReturnsVoid: true } invoke } } ||
            invoke.Parameters.Length != 2 || invoke.Parameters.Any(parameter => parameter.RefKind != RefKind.None) ||
            !context.Compilation.ClassifyCommonConversion(receiver, invoke.Parameters[0].Type).IsImplicit ||
            !context.Compilation.IsSymbolAccessibleWithin(member, owner, receiver))
        {
            Report(context, assignment, "tx:Call requires a public instance event with a void (sender, args) delegate.");
            return true;
        }

        if (context.DataType is not { IsReferenceType: true } model)
        {
            Report(context, assignment, "Declare the event receiver's view-model type with x:DataType or tx:Scope.DataType before using tx:Call.");
            return true;
        }

        if (!TryReadOptions(assignment.Value, out var source, out var guard))
        {
            Report(context, assignment, "Use tx:Call Method(arguments) with an optional When expression.");
            return true;
        }

        var receiverName = TypeName(receiver);
        var senderType = TypeName(invoke.Parameters[0].Type);
        var argsType = TypeName(invoke.Parameters[1].Type);
        var modelName = TypeName(model);
        var parameters = modelName + " __context, " + receiverName + " __sender, " + argsType + " __args";
        if (!TryValidateInvocation(assignment, context, ParseInvocation(context, source), parameters,
                eventOperands: true, out var rewritten, out var awaits))
            return true;

        string? guardExpression = null;
        if (guard is not null)
        {
            if (!guardedReceivers.Add(node) || HasIsEnabled(node, receiver, viewType, context))
            {
                Report(context, assignment, "A tx:Call When guard owns IsEnabled. Remove the authored IsEnabled or use one When guard on this element.");
                return true;
            }

            if (!TryValidateGuard(assignment, context, guard, modelName, out guardExpression))
                return true;

            var bindingAssignment = assignment with { PropertyName = "IsEnabled", Value = "{= " + guard + "}" };
            var boolType = context.Compilation.GetSpecialType(SpecialType.System_Boolean);
            if (!WpfExpressionBinding.TryBind(bindingAssignment, boolType, context.WithoutElementNames(), out guardBinding,
                    targetOwner: receiver, targetProperty: "IsEnabled", eventGuard: true))
            {
                Report(context, assignment, "When must be a reactive Boolean expression on the view model.");
                return true;
            }
        }

        handler = "__WXSG_Call_" + assignment.Line.ToString(CultureInfo.InvariantCulture) +
            "_" + assignment.Column.ToString(CultureInfo.InvariantCulture);
        var inFlightField = awaits && guardExpression is not null ? handler + "_InFlight" : null;
        if (owner.GetMembers(handler).Length != 0 ||
            inFlightField is not null && owner.GetMembers(inFlightField).Length != 0)
        {
            Report(context, assignment, "The generated tx:Call handler or its execution state conflicts with a member already declared on the view.");
            handler = null;
            return true;
        }

        calls.Add((assignment.Line, assignment.Column),
            new Call(handler, receiverName, senderType, argsType, modelName, rewritten, awaits, guardExpression, inFlightField));
        return true;
    }

    internal static InvocationExpressionSyntax? ParseInvocation(BindingContext context, string source) =>
        SyntaxFactory.ParseExpression(source, options: context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions)
            as InvocationExpressionSyntax;

    internal static bool TryValidateInvocation(XamlPropertyAssignment assignment, BindingContext context,
        InvocationExpressionSyntax? call, string parameters, bool eventOperands, out string rewritten, out bool awaits,
        bool parentCall = false)
    {
        rewritten = string.Empty;
        awaits = false;
        if (call is not InvocationExpressionSyntax
            { Expression: IdentifierNameSyntax method, ContainsDiagnostics: false } invocation ||
            invocation.ArgumentList.Arguments.Any(argument => argument.RefKindKeyword.RawKind != 0))
        {
            Report(context, assignment, "tx:Call requires a single view-model method invocation with value arguments.");
            return false;
        }

        var expressions = ImmutableArray.CreateBuilder<ArgumentSyntax>();
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            var expression = WpfExpressionBinding.RewriteCallExpression(argument.Expression, context, eventOperands, out var argumentError, parentCall);
            if (expression is null)
            {
                Report(context, assignment, argumentError!);
                return false;
            }
            expressions.Add(argument.WithExpression(expression));
        }

        rewritten = (parentCall ? "__parent." : "__context.") + method.Identifier.Text + "(" + string.Join(", ", expressions) + ")";
        var validationName = eventOperands ? "__WXSG_ValidateEventCall" : "__WXSG_ValidateCommandCall";
        var validation = WpfBindingValidationContext.GetSnapshot(context, validationName, parameters, rewritten, returnType: "void");
        var body = validation.Tree.GetRoot().DescendantNodes().OfType<ArrowExpressionClauseSyntax>().Single().Expression;
        if (FirstError(validation) is { } invocationError)
        {
            Report(context, assignment, invocationError);
            return false;
        }
        if (validation.Model.GetSymbolInfo(body).Symbol is not IMethodSymbol { IsStatic: false, MethodKind: MethodKind.Ordinary } calledMethod ||
            !TryClassifyReturn(calledMethod, validation.Compilation, out awaits))
        {
            Report(context, assignment, "tx:Call requires an instance method returning void, Task, or ValueTask.");
            return false;
        }
        return true;
    }

    internal static bool TryValidateGuard(XamlPropertyAssignment assignment, BindingContext context,
        string guard, string modelName, out string? guardExpression, string? parentName = null)
    {
        guardExpression = null;
        var parseOptions = context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var condition = SyntaxFactory.ParseExpression(guard, options: parseOptions);
        if (condition.ContainsDiagnostics)
        {
            Report(context, assignment, condition.GetDiagnostics().First().GetMessage());
            return false;
        }
        var rewrittenCondition = WpfExpressionBinding.RewriteCallExpression(condition, context,
            eventOperands: false, out var conditionError, parentCall: parentName is not null);
        if (rewrittenCondition is null)
        {
            Report(context, assignment, conditionError!);
            return false;
        }
        guardExpression = rewrittenCondition.ToString();
        var proof = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateCallGuard",
            modelName + " __context" + (parentName is null ? "" : ", " + parentName + " __parent"),
            guardExpression, returnType: "bool");
        var body = proof.Tree.GetRoot().DescendantNodes().OfType<ArrowExpressionClauseSyntax>().Single().Expression;
        if (FirstError(proof) is { } guardError)
        {
            Report(context, assignment, "When requires a Boolean expression. " + guardError);
            return false;
        }
        if (proof.Model.GetTypeInfo(body).Type?.SpecialType != SpecialType.System_Boolean)
        {
            Report(context, assignment, "When must evaluate to Boolean.");
            return false;
        }
        return true;
    }

    internal string Emit(XamlDocumentModel document)
    {
        if (calls.Count == 0) return string.Empty;

        var builder = new StringBuilder();
        var namespaceName = string.Join(".", document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
        builder.AppendLine("#nullable disable");
        if (namespaceName.Length != 0)
        {
            builder.AppendLine("namespace " + namespaceName);
            builder.AppendLine("{");
        }
        builder.AppendLine("partial class " + CodeGenUtilities.EscapeIdentifier(document.ClassName));
        builder.AppendLine("{");
        foreach (var call in calls.Values.OrderBy(call => call.Handler, StringComparer.Ordinal))
        {
            var pendingField = call.InFlightField;
            if (pendingField is not null)
            {
                var tableType = "global::System.Runtime.CompilerServices.ConditionalWeakTable<" + call.ReceiverType + ", object>";
                builder.Append("    private static readonly ").Append(tableType).Append(' ').Append(pendingField)
                    .Append(" = new ").Append(tableType).AppendLine("();");
            }

            builder.Append("    private ").Append(call.Awaits ? "async " : "").Append("void ").Append(call.Handler)
                .Append('(').Append(call.SenderType).Append(" __origin, ").Append(call.ArgsType).AppendLine(" __args)");
            builder.AppendLine("    {");
            builder.Append("        if (!(__origin is ").Append(call.ReceiverType)
                .Append(" __sender) || !(__sender.DataContext is ").Append(call.ModelType).AppendLine(" __context)) return;");
            if (call.Guard is not null)
                builder.Append("        if (!__sender.IsEnabled || !(").Append(call.Guard).AppendLine(")) return;");
            if (pendingField is not null)
            {
                // A WPF event and its captured continuation use the receiver's Dispatcher.
                builder.Append("        if (").Append(pendingField).AppendLine(".TryGetValue(__sender, out _)) return;");
                builder.Append("        ").Append(pendingField).AppendLine(".Add(__sender, new object());");
                builder.AppendLine("        try");
                builder.AppendLine("        {");
                builder.Append("            await ").Append(call.Invocation).AppendLine(";");
                builder.AppendLine("        }");
                builder.AppendLine("        finally");
                builder.AppendLine("        {");
                builder.Append("            ").Append(pendingField).AppendLine(".Remove(__sender);");
                builder.AppendLine("        }");
            }
            else
                builder.Append("        ").Append(call.Awaits ? "await " : "").Append(call.Invocation).AppendLine(";");
            builder.AppendLine("    }");
        }
        builder.AppendLine("}");
        if (namespaceName.Length != 0) builder.AppendLine("}");
        return builder.ToString();
    }

    internal static void Report(BindingContext context, XamlPropertyAssignment assignment, string message)
    {
        var diagnostic = new DiagnosticInfo(DiagnosticId, message, context.Document.FilePath,
            assignment.Line, assignment.Column, IsError: true);
        context.Diagnostics.Add(diagnostic);
        if (assignment.Value.Length != 0)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, new TextSpan(0, assignment.Value.Length));
    }

    private static string TypeName(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static string? FirstError(WpfBindingValidationContext.Snapshot validation) =>
        validation.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)?.GetMessage();

    internal static bool IsCall(string value, BindingContext context) =>
        MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(value, out var inner) &&
        XamlMarkupArgumentSemantics.TryParseHead(inner, out var name, out _) &&
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) &&
        local == "Call" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri);

    private static bool ContainsCall(string value, BindingContext context)
    {
        if (IsCall(value, context)) return true;
        if (!Parser.TryParseMarkupExtension(value, out var markup)) return false;
        return markup.Arguments.Any(argument =>
        {
            var raw = (argument.RawValue ?? argument.Value).Trim();
            return raw.IndexOf(":Call", StringComparison.Ordinal) >= 0 &&
                !XamlQuotedValueSemantics.IsWrapped(raw) && !raw.StartsWith("{}", StringComparison.Ordinal) &&
                ContainsCall(raw, context);
        });
    }

    internal static bool TryReadOptions(string value, out string source, out string? guard)
    {
        source = "";
        guard = null;
        if (!Parser.TryParseMarkupExtension(value, out var markup) || markup.PositionalArguments.Length != 1 ||
            markup.Arguments.Length is < 1 or > 2 || markup.Arguments[0].IsNamed) return false;
        source = XamlQuotedValueSemantics.TrimAndUnquote(markup.Arguments[0].RawValue ?? markup.Arguments[0].Value).Trim();
        if (markup.Arguments.Length == 1) return source.Length != 0;
        if (markup.Arguments[1] is not { IsNamed: true, Name: "When" } option) return false;
        var condition = XamlQuotedValueSemantics.TrimAndUnquote(option.RawValue ?? option.Value).Trim();
        if (MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(condition, out var inner) && inner.StartsWith("=", StringComparison.Ordinal))
            condition = inner.Substring(1).Trim();
        guard = CSharpExpressionTextSemantics.NormalizeExpressionCode(condition);
        return source.Length != 0 && guard.Length != 0;
    }

    private static INamedTypeSymbol? ReadReceiver(INamedTypeSymbol receiver, BindingContext context)
    {
        foreach (var name in new[] { "FrameworkElement", "FrameworkContentElement" })
            if (WpfKnownTypeResolver.TryResolve("System.Windows", name, context.Compilation, out var type) &&
                type is not null && TypeMemberFinder.IsSameOrDerivedFrom(receiver, type) &&
                TypeMemberFinder.FindProperty(receiver, "DataContext") is { } property &&
                SymbolEqualityComparer.Default.Equals(property.ContainingType, type))
                return type;
        return null;
    }

    private static bool HasIsEnabled(XamlObjectNode node, INamedTypeSymbol receiver, INamedTypeSymbol viewType, BindingContext context)
    {
        var ownerName = viewType.Name == "FrameworkElement" ? "UIElement" : "ContentElement";
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", ownerName, context.Compilation, out var owner) ||
            TypeMemberFinder.FindProperty(receiver, "IsEnabled") is not { } property ||
            !SymbolEqualityComparer.Default.Equals(property.ContainingType, owner))
            return true;

        return node.PropertyAssignments.Any(value => IsEnabled(value.PropertyName, value.XmlNamespace, context)) ||
            node.PropertyElements.Any(value => IsEnabled(value.PropertyName, value.XmlNamespace, context.WithXmlNamespaces(value.XmlNamespaces)));

        bool IsEnabled(string name, string uri, BindingContext scope) =>
            WpfNativeMarkupRewriter.IsCanonicalProperty(name, uri, node.XmlNamespace, receiver, scope,
                "System.Windows", ownerName, "IsEnabled", respectExplicitOwner: true);
    }

    private static bool TryClassifyReturn(IMethodSymbol method, Compilation compilation, out bool awaits)
    {
        var type = method.ReturnType.OriginalDefinition;
        awaits = new[] { "Task", "ValueTask", "Task`1", "ValueTask`1" }.Any(name =>
            SymbolEqualityComparer.Default.Equals(type, compilation.GetTypeByMetadataName("System.Threading.Tasks." + name)));
        return method.ReturnsVoid || awaits;
    }

    private sealed record Call(string Handler, string ReceiverType, string SenderType, string ArgsType, string ModelType,
        string Invocation, bool Awaits, string? Guard, string? InFlightField);
}
