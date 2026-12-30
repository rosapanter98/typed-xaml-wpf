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
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed class WpfNativeEventCalls
{
    internal const string DiagnosticId = "TX0233";
    internal const string GuardExceptionFilter =
        "catch (global::System.Exception error) when (error is global::System.NullReferenceException || " +
        "error is global::System.IndexOutOfRangeException || error is global::System.ArgumentOutOfRangeException || " +
        "error is global::System.Collections.Generic.KeyNotFoundException || error is global::System.InvalidCastException || " +
        "error is global::System.DivideByZeroException || error is global::System.OverflowException || error is global::System.FormatException || " +
        "error is global::System.InvalidOperationException)";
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

        if (!TryReadOptions(assignment.Value, context, out var source, out var guard))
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
                eventOperands: true, out var rewritten, out var awaits, out var receiverChecks, out var receiverLocals))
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
                    targetOwner: receiver, targetProperty: "IsEnabled", eventGuard: assignment))
            {
                Report(context, assignment, "When must be a reactive Boolean expression on the view model.");
                return true;
            }
        }

        handler = "__WXSG_Call_" + assignment.Line.ToString(CultureInfo.InvariantCulture) +
            "_" + assignment.Column.ToString(CultureInfo.InvariantCulture);
        var inFlightField = awaits && guardExpression is not null ? handler + "_InFlight" : null;
        var runMethod = awaits ? handler + "_Run" : null;
        if (owner.GetMembers(handler).Length != 0 ||
            inFlightField is not null && owner.GetMembers(inFlightField).Length != 0 ||
            runMethod is not null && owner.GetMembers(runMethod).Length != 0)
        {
            Report(context, assignment, "The generated tx:Call handler or its execution state conflicts with a member already declared on the view.");
            handler = null;
            return true;
        }

        calls.Add((assignment.Line, assignment.Column),
            new Call(handler, receiverName, senderType, argsType, modelName, rewritten, awaits, guardExpression, inFlightField,
                runMethod, receiverChecks, receiverLocals));
        return true;
    }

    internal static InvocationExpressionSyntax? ParseInvocation(BindingContext context, string source)
    {
        if (context.NativePathQuery?.ProbeMember is { } probe && (source == probe || source == "Parent." + probe))
            source += "()";
        return SyntaxFactory.ParseExpression(WpfExpressionText.Normalize(source, context), options: context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions)
            as InvocationExpressionSyntax;
    }

    internal static bool TryValidateInvocation(XamlPropertyAssignment assignment, BindingContext context,
        InvocationExpressionSyntax? call, string parameters, bool eventOperands, out string rewritten, out bool awaits,
        out ImmutableArray<string> receiverChecks, out ImmutableArray<string> receiverLocals,
        bool parentCall = false, bool rowCall = false, INamedTypeSymbol? parentType = null)
    {
        rewritten = string.Empty;
        awaits = false;
        receiverChecks = ImmutableArray<string>.Empty;
        receiverLocals = ImmutableArray<string>.Empty;
        if (call is not InvocationExpressionSyntax
            { Expression: IdentifierNameSyntax method, ContainsDiagnostics: false } invocation ||
            invocation.ArgumentList.Arguments.Any(argument => argument.RefKindKeyword.RawKind != 0))
        {
            Report(context, assignment, "tx:Call requires a single view-model method invocation with value arguments.");
            return false;
        }

        var candidateMethods = FindCandidateMethods(context, parentCall ? parentType : context.DataType,
            method.Identifier.ValueText, invocation.ArgumentList.Arguments);
        var expressions = ImmutableArray.CreateBuilder<ArgumentSyntax>();
        for (var index = 0; index < invocation.ArgumentList.Arguments.Count; index++)
        {
            var argument = invocation.ArgumentList.Arguments[index];
            if (context.NativePathQuery?.ProbeMember is { } marker &&
                argument.Expression is IdentifierNameSyntax identifier && identifier.Identifier.ValueText == marker)
            {
                expressions.Add(argument.WithExpression(SyntaxFactory.ParseExpression("__context." + marker)));
                continue;
            }
            var candidateEnums = CollectCandidateEnumTypes(candidateMethods, argument, index);
            var expression = WpfExpressionBinding.RewriteCallExpression(argument.Expression, context, eventOperands,
                out var argumentError, parentCall, rowCall, candidateEnums);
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
        if (context.NativePathQuery is { ProbeMember: not null } query && body is InvocationExpressionSyntax candidate)
            CollectCallMembers(validation, candidate, query, eventOperands, parentCall, rowCall);
        if (FirstError(validation) is { } invocationError)
        {
            // 'x' is a char, as in C#. When no overload takes it, read it as one-character text.
            var characters = invocation.ArgumentList.Arguments.Select(argument => argument.Expression)
                .Where(argument => argument.IsKind(SyntaxKind.CharacterLiteralExpression)).ToArray();
            if (characters.Length != 0)
                return TryValidateInvocation(assignment, context, invocation.ReplaceNodes(characters, (_, literal) =>
                    SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression,
                        SyntaxFactory.Literal(((LiteralExpressionSyntax)literal).Token.ValueText))), parameters,
                    eventOperands, out rewritten, out awaits, out receiverChecks, out receiverLocals, parentCall, rowCall, parentType);
            Report(context, assignment, invocationError);
            return false;
        }
        if (validation.Model.GetSymbolInfo(body).Symbol is not IMethodSymbol { IsStatic: false, MethodKind: MethodKind.Ordinary } calledMethod ||
            !TryClassifyReturn(calledMethod, validation.Compilation, out awaits))
        {
            Report(context, assignment, "tx:Call requires an instance method returning void, Task, or ValueTask.");
            return false;
        }
        if (body is InvocationExpressionSyntax validatedInvocation)
            rewritten = EmitNullSafeReceiverGuards(validatedInvocation, validation.Model, out receiverChecks, out receiverLocals);
        return true;
    }

    private static IReadOnlyList<IMethodSymbol> FindCandidateMethods(BindingContext context, INamedTypeSymbol? receiver,
        string methodName, SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        if (receiver is null) return Array.Empty<IMethodSymbol>();
        var owner = context.Document.ClassFullName is { Length: > 0 } className
            ? context.Compilation.GetTypeByMetadataName(className)
            : null;
        ISymbol within = owner ?? (ISymbol)context.Compilation.Assembly;
        List<IMethodSymbol>? methods = null;
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiver))
        {
            foreach (var candidate in type.GetMembers(methodName).OfType<IMethodSymbol>())
            {
                if (candidate is not { IsStatic: false, MethodKind: MethodKind.Ordinary } ||
                    !context.Compilation.IsSymbolAccessibleWithin(candidate, within, receiver))
                    continue;
                if (!AcceptsArguments(candidate, arguments)) continue;
                methods ??= new List<IMethodSymbol>();
                methods.Add(candidate);
            }
        }
        return methods ?? (IReadOnlyList<IMethodSymbol>)Array.Empty<IMethodSymbol>();
    }

    // A name on another argument can disambiguate two enum short names. Check
    // the parameter list first and leave type conversions and overload ranking to Roslyn.
    private static bool AcceptsArguments(IMethodSymbol method, SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        var required = method.Parameters.Count(parameter => !parameter.IsOptional && !parameter.IsParams);
        if (required > arguments.Count) return false;
        var positionalCount = 0;
        var reordered = false;
        HashSet<int>? supplied = null;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            var parameter = ArgumentParameter(method, argument, index);
            if (parameter is null) return false;
            if (!parameter.IsParams)
            {
                supplied ??= new HashSet<int>();
                if (!supplied.Add(parameter.Ordinal)) return false;
            }
            if (argument.NameColon is not null)
            {
                if (parameter.Ordinal < positionalCount) return false;
                reordered |= parameter.Ordinal != index;
            }
            else
            {
                if (reordered) return false;
                positionalCount = index + 1;
            }
            if (!parameter.IsOptional && !parameter.IsParams) required--;
        }
        return required == 0;
    }

    private static IParameterSymbol? ArgumentParameter(IMethodSymbol method, ArgumentSyntax argument, int position)
    {
        if (argument.NameColon is { } named)
            return method.Parameters.FirstOrDefault(item => item.Name == named.Name.Identifier.ValueText);
        if (position < method.Parameters.Length)
            return method.Parameters[position];
        return method.Parameters.Length > 0 && method.Parameters[method.Parameters.Length - 1].IsParams
            ? method.Parameters[method.Parameters.Length - 1] : null;
    }

    private static IReadOnlyList<INamedTypeSymbol>? CollectCandidateEnumTypes(
        IReadOnlyList<IMethodSymbol> methods, ArgumentSyntax argument, int position)
    {
        if (methods.Count == 0) return null;
        List<INamedTypeSymbol>? enums = null;
        foreach (var method in methods)
        {
            var parameter = ArgumentParameter(method, argument, position);
            if (parameter is null) continue;
            var type = parameter.IsParams && parameter.Type is IArrayTypeSymbol array ? array.ElementType : parameter.Type;
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                type = nullable.TypeArguments[0];
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                enums ??= new List<INamedTypeSymbol>();
                if (!enums.Any(existing => SymbolEqualityComparer.Default.Equals(existing, enumType)))
                    enums.Add(enumType);
            }
        }
        return enums;
    }

    private static string EmitNullSafeReceiverGuards(InvocationExpressionSyntax invocation, SemanticModel model,
        out ImmutableArray<string> checks, out ImmutableArray<string> locals)
    {
        var checkBuilder = ImmutableArray.CreateBuilder<string>();
        var localBuilder = ImmutableArray.CreateBuilder<string>();
        var rewrittenArgs = new List<string>(invocation.ArgumentList.Arguments.Count);
        var modified = false;

        for (var argIndex = 0; argIndex < invocation.ArgumentList.Arguments.Count; argIndex++)
        {
            var argument = invocation.ArgumentList.Arguments[argIndex];
            if (TryGuardMemberChain(argument.Expression, model, argIndex, checkBuilder, localBuilder, out var guardedExpression))
            {
                modified = true;
                rewrittenArgs.Add(argument.NameColon is { } nameColon
                    ? nameColon.ToString().Trim() + " " + guardedExpression
                    : guardedExpression);
            }
            else
                rewrittenArgs.Add(argument.ToString());
        }

        checks = checkBuilder.ToImmutable();
        locals = localBuilder.ToImmutable();
        return modified
            ? invocation.Expression + "(" + string.Join(", ", rewrittenArgs) + ")"
            : invocation.ToString();
    }

    private static bool TryGuardMemberChain(ExpressionSyntax expression, SemanticModel model, int argIndex,
        ImmutableArray<string>.Builder checks, ImmutableArray<string>.Builder locals, out string rewritten)
    {
        rewritten = string.Empty;
        if (Unwrap(expression) is not MemberAccessExpressionSyntax leaf) return false;

        var segments = new List<MemberAccessExpressionSyntax>();
        ExpressionSyntax cursor = leaf;
        while (cursor is MemberAccessExpressionSyntax access)
        {
            segments.Add(access);
            cursor = Unwrap(access.Expression);
        }
        if (segments.Count < 2 || cursor is not IdentifierNameSyntax root ||
            root.Identifier.ValueText is not ("__context" or "__parent" or "__item" or "__sender" or "__args"))
            return false;

        segments.Reverse();
        var current = root.ToString();
        var hoisted = false;
        var step = 0;
        for (var index = 0; index < segments.Count - 1; index++)
        {
            var segment = segments[index];
            current += "." + segment.Name;
            var type = model.GetTypeInfo(segment).Type;
            if (type is { IsReferenceType: true })
            {
                var local = "__arg" + argIndex.ToString(CultureInfo.InvariantCulture) + "_" +
                    step.ToString(CultureInfo.InvariantCulture);
                step++;
                locals.Add(local);
                checks.Add("var " + local + " = " + current + ";");
                checks.Add("if (global::System.Object.ReferenceEquals(" + local + ", null)) return;");
                current = local;
                hoisted = true;
            }
        }

        if (!hoisted) return false;
        rewritten = current + "." + segments[segments.Count - 1].Name;
        return true;

        static ExpressionSyntax Unwrap(ExpressionSyntax value)
        {
            while (value is ParenthesizedExpressionSyntax group) value = group.Expression;
            return value;
        }
    }

    // The editor probe is in the same generated invocation the compiler checks.
    // Look up symbols in that compilation, including inherited members and the
    // actual sender, event argument and parent template parameter types.
    private static void CollectCallMembers(WpfBindingValidationContext.Snapshot proof,
        InvocationExpressionSyntax call, WpfNativePathQuery query, bool eventOperands, bool parentCall, bool rowCall)
    {
        var probe = call.DescendantNodes().OfType<IdentifierNameSyntax>()
            .FirstOrDefault(name => name.Identifier.ValueText == query.ProbeMember);
        if (probe?.Parent is not MemberAccessExpressionSyntax access || access.Name != probe ||
            proof.Model.GetTypeInfo(access.Expression).Type is not INamedTypeSymbol receiver)
            return;

        bool IsCallable(IMethodSymbol method) =>
            method is { IsStatic: false, MethodKind: MethodKind.Ordinary, CanBeReferencedByName: true } &&
            method.ContainingType.SpecialType != SpecialType.System_Object &&
            !method.Parameters.Any(p => p.RefKind is RefKind.Out or RefKind.Ref) &&
            TryClassifyReturn(method, proof.Compilation, out _);

        void Offer(string name)
        {
            if (name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                query.Members!.Add(SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name);
        }

        var symbols = proof.Model.LookupSymbols(probe.SpanStart, receiver);
        if (access == call.Expression)
        {
            foreach (var method in symbols.OfType<IMethodSymbol>().Where(IsCallable))
                Offer(method.Name);
            return;
        }

        var argument = probe.Ancestors().OfType<ArgumentSyntax>().FirstOrDefault(a => a.Parent == call.ArgumentList);
        if (argument is null) return;
        var position = call.ArgumentList.Arguments.IndexOf(argument);
        var parameters = proof.Model.GetMemberGroup(call.Expression).OfType<IMethodSymbol>()
            .Where(IsCallable)
            .Select(method => argument.NameColon is { } named
                ? method.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.ValueText)
                : position < method.Parameters.Length ? method.Parameters[position]
                : method.Parameters.LastOrDefault() is { IsParams: true } rest ? rest : null)
            .OfType<IParameterSymbol>().ToArray();
        if (parameters.Length == 0) return;

        bool Accepts(ITypeSymbol type) => access != argument.Expression ||
            parameters.Any(p => p.Type.TypeKind == TypeKind.TypeParameter ||
                proof.Compilation.ClassifyCommonConversion(type, p.Type).IsImplicit ||
                p is { IsParams: true, Type: IArrayTypeSymbol array } &&
                    proof.Compilation.ClassifyCommonConversion(type, array.ElementType).IsImplicit);

        foreach (var property in symbols.OfType<IPropertySymbol>())
            if (property.CanBeReferencedByName && WpfCompiledBinding.IsSupportedPathProperty(property, false) &&
                Accepts(property.Type))
                Offer(property.Name);

        if (access.Expression is not IdentifierNameSyntax { Identifier.ValueText: "__context" } ||
            !eventOperands && !parentCall && !rowCall) return;
        foreach (var parameter in proof.Model.LookupSymbols(probe.SpanStart).OfType<IParameterSymbol>())
        {
            if (!Accepts(parameter.Type)) continue;
            if (eventOperands && parameter.Name is "__sender" or "__args") Offer(parameter.Name.Substring(2));
            if (parentCall && parameter.Name == "__context" || rowCall && parameter.Name == "__item") Offer("Item");
            if (parentCall && parameter.Name == "__parent") Offer("Parent");
        }
    }

    internal static bool TryValidateGuard(XamlPropertyAssignment assignment, BindingContext context,
        string guard, string modelName, out string? guardExpression, string? parentName = null, string? rowName = null)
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
            eventOperands: false, out var conditionError, parentCall: parentName is not null, rowCall: rowName is not null);
        if (rewrittenCondition is null)
        {
            Report(context, assignment, conditionError!);
            return false;
        }
        guardExpression = rewrittenCondition.ToString();
        var proof = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateCallGuard",
            modelName + " __context" + (parentName is null ? "" : ", " + parentName + " __parent") +
            (rowName is null ? "" : ", " + rowName + " __item"),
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
                var tableType = "global::System.Runtime.CompilerServices.ConditionalWeakTable<" + call.ReceiverType +
                    ", global::System.Runtime.CompilerServices.StrongBox<bool>>";
                builder.Append("    private static readonly ").Append(tableType).Append(' ').Append(pendingField)
                    .Append(" = new ").Append(tableType).AppendLine("();");
            }

            builder.Append("    private void ").Append(call.Handler)
                .Append('(').Append(call.SenderType).Append(" __origin, ").Append(call.ArgsType).AppendLine(" __args)");
            builder.AppendLine("    {");
            builder.Append("        if (!(__origin is ").Append(call.ReceiverType)
                .Append(" __sender) || !(__sender.DataContext is ").Append(call.ModelType).AppendLine(" __context)) return;");
            if (call.Awaits)
                builder.Append("        ").Append(call.RunMethod).AppendLine("(__context, __sender, __args);");
            else
            {
                EmitGuard(builder, call, "        ");
                EmitReceiverChecks(builder, call, "        ");
                builder.Append("        ").Append(call.Invocation).AppendLine(";");
            }
            builder.AppendLine("    }");
            if (call.Awaits)
                EmitAsyncInvocation(builder, call);
        }
        builder.AppendLine("}");
        if (namespaceName.Length != 0) builder.AppendLine("}");
        return builder.ToString();
    }

    private static void EmitGuard(StringBuilder builder, Call call, string indent)
    {
        if (call.Guard is null) return;
        builder.Append(indent).AppendLine("if (!__sender.IsEnabled) return;");
        builder.Append(indent).Append("try { if (!(").Append(call.Guard).AppendLine(")) return; }");
        builder.Append(indent).Append(GuardExceptionFilter).AppendLine(" { return; }");
    }

    private static void EmitReceiverChecks(StringBuilder builder, Call call, string indent)
    {
        foreach (var statement in call.ReceiverChecks)
            builder.Append(indent).AppendLine(statement);
    }

    private static void EmitAsyncInvocation(StringBuilder builder, Call call)
    {
        // A static helper method keeps the view out of the state machine, including in Debug builds,
        // and compiles under C# 7.3 (net48). Release operands after invoking the model, before awaiting.
        builder.Append("    private static async void ").Append(call.RunMethod)
            .Append('(').Append(call.ModelType).Append(" __context, ")
            .Append(call.ReceiverType).Append(" __sender, ").Append(call.ArgsType).AppendLine(" __args)");
        builder.AppendLine("    {");
        var indent = "        ";
        EmitGuard(builder, call, indent);
        EmitReceiverChecks(builder, call, indent);
        if (call.InFlightField is { } field)
        {
            // The dispatcher serializes entry and completion. Only this token needs to survive the await.
            builder.Append("        var __busy = ").Append(field).AppendLine(".GetOrCreateValue(__sender);");
            builder.AppendLine("        if (__busy.Value) return;");
            builder.AppendLine("        __busy.Value = true;");
            builder.AppendLine("        try");
            builder.AppendLine("        {");
            indent += "    ";
        }
        builder.Append(indent).Append("var __pending = ").Append(call.Invocation).AppendLine(";");
        builder.Append(indent).AppendLine("__context = default;");
        builder.Append(indent).AppendLine("__sender = default;");
        builder.Append(indent).AppendLine("__args = default;");
        foreach (var local in call.ReceiverLocals)
            builder.Append(indent).Append(local).AppendLine(" = default;");
        builder.Append(indent).AppendLine("await __pending;");
        if (call.InFlightField is not null)
        {
            builder.AppendLine("        }");
            builder.AppendLine("        finally { __busy.Value = false; }");
        }
        builder.AppendLine("    }");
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

    internal static bool IsCall(string value, BindingContext context, bool nested = false) =>
        MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(value, out var inner) &&
        XamlMarkupArgumentSemantics.TryParseHead(inner, out var name, out _) &&
        (!nested && name == "Call" && WpfMarkupExtensionSemantics.IsImplicitExtension(name, value, context) ||
         XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) &&
         local == "Call" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri));

    private static bool ContainsCall(string value, BindingContext context, bool nested = false)
    {
        if (IsCall(value, context, nested)) return true;
        if (!Parser.TryParseMarkupExtension(value, out var markup)) return false;
        return markup.Arguments.Any(argument =>
        {
            var raw = (argument.RawValue ?? argument.Value).Trim();
            return raw.IndexOf(":Call", StringComparison.Ordinal) >= 0 &&
                !XamlQuotedValueSemantics.IsWrapped(raw) && !raw.StartsWith("{}", StringComparison.Ordinal) &&
                ContainsCall(raw, context, nested: true);
        });
    }

    internal static bool TryReadOptions(string value, BindingContext context, out string source, out string? guard)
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
        guard = WpfExpressionText.Normalize(condition, context);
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
        string Invocation, bool Awaits, string? Guard, string? InFlightField, string? RunMethod,
        ImmutableArray<string> ReceiverChecks, ImmutableArray<string> ReceiverLocals);
}
